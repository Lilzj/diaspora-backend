using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.Community.Extensibility.Content;

namespace Diaspora.Modules.CommunityLife.Infrastructure.Community;

/// <summary>
/// Lets B6 describe an event that is being discussed, shared or reported in the feed.
/// <para>
/// <b>This is the whole of B12's coupling to Community, and it points one way.</b> B6 holds a typed
/// reference rather than a copy, so an event that is cancelled or hidden stops rendering in every
/// thread that mentions it without B6 knowing anything about events.
/// </para>
/// <para>
/// <b>A deleted or missing event is described rather than omitted.</b> A comment thread about
/// something that has gone needs to say so; returning null would leave B6 rendering an empty card
/// with no explanation, which reads as a bug rather than as a withdrawal.
/// </para>
/// <para>
/// <b>Describes only; it no longer moderates (7 Nov 2026).</b> Its moderation hook hid, suspended
/// and even archived the event on a Community decision, recording nobody as the moderator and a
/// stock sentence as the reason. Staff now act on an event only through its Trust case, carried
/// out by
/// <c>CommunityEventModerationTarget</c> with the real moderator and their note.
/// </para>
/// </summary>
public sealed class CommunityEventContentSource : ICommentableContentSource
{
    private readonly ICommunityEventRepository _events;
    private readonly CommunityLifeAuthorizationService _authorization;

    public CommunityEventContentSource(
        ICommunityEventRepository events, CommunityLifeAuthorizationService authorization)
    {
        _events = events;
        _authorization = authorization;
    }

    public CommunityContentType ContentType => CommunityContentType.Event;

    public async Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default)
    {
        var found = await _events.FindManyAsync([CommunityEventId.From(contentId)], cancellationToken);

        return found.Count == 1
            && (await _authorization.RequireEventReadAsync(found[0], cancellationToken)).IsSuccess;
    }

    public async Task<ContentDescriptor?> DescribeAsync(
        Guid contentId, CancellationToken cancellationToken = default)
    {
        if (contentId == Guid.Empty)
        {
            return null;
        }

        var communityEvent = await _events.GetIncludingDeletedAsync(
            CommunityEventId.From(contentId), cancellationToken);

        return communityEvent is null
            ? Missing(contentId)
            : await DescribeAsync(communityEvent, cancellationToken);
    }

    public async Task<IReadOnlyDictionary<Guid, ContentDescriptor>> DescribeManyAsync(
        IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);

        var described = new Dictionary<Guid, ContentDescriptor>();

        if (contentIds.Count == 0)
        {
            return described;
        }

        var ids = contentIds.Where(id => id != Guid.Empty).Distinct().ToList();

        // One batched read. B6 batches its own calls, so this is bounded by a page of the feed.
        var events = await _events.FindManyAsync(
            [.. ids.Select(CommunityEventId.From)], cancellationToken);

        foreach (var communityEvent in events)
        {
            described[communityEvent.Id.Value] = await DescribeAsync(communityEvent, cancellationToken);
        }

        // Anything the read did not return has gone. Described rather than dropped, so the feed can
        // say so.
        foreach (var id in ids.Where(id => !described.ContainsKey(id)))
        {
            described[id] = Missing(id);
        }

        return described;
    }

    private async Task<ContentDescriptor> DescribeAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken) =>
        new()
        {
            Reference = ContentReference.Create(
                CommunityContentType.Event, communityEvent.Id.Value),
            AuthorId = communityEvent.OrganizerUserId.Value,
            Title = communityEvent.Title.Value,

            // Nobody can open one whose organizer is waiting for their account to be deleted, so nobody
            // comments on it, saves it or shares it.
            Exists = !communityEvent.IsDeleted
                && communityEvent.Status != EventStatus.Archived
                && !await _authorization.IsHiddenByLeavingAsync(communityEvent, cancellationToken),
            Visibility = ToVisibility(communityEvent),
            CountryCode = communityEvent.Location.CountryCode,
            AreaId = communityEvent.Location.NeighborhoodAreaId,

            // An event that has finished stops taking comments. A thread that stays open on a
            // funeral or a cancelled fundraiser is where the worst of a feed collects.
            AcceptsComments = communityEvent.Status
                is EventStatus.Published or EventStatus.InProgress
        };

    private static ContentDescriptor Missing(Guid contentId) =>
        new()
        {
            Reference = ContentReference.Create(CommunityContentType.Event, contentId),
            AuthorId = Guid.Empty,
            Title = string.Empty,
            Exists = false,
            Visibility = VisibilityLevel.Private,
            AcceptsComments = false
        };

    /// <summary>
    /// B12's visibility restated in B6's vocabulary.
    /// <para>
    /// A hidden or suspended event reports private whatever its own visibility says, so moderation
    /// takes effect in the feed without B6 having to know what moderation means here.
    /// </para>
    /// </summary>
    private static VisibilityLevel ToVisibility(CommunityEvent communityEvent)
    {
        if (communityEvent.ModerationState is CommunityLifeModerationState.Hidden
            or CommunityLifeModerationState.Suspended)
        {
            return VisibilityLevel.Private;
        }

        return communityEvent.Visibility switch
        {
            EventVisibility.Public => VisibilityLevel.Public,
            EventVisibility.Unlisted => VisibilityLevel.Public,
            EventVisibility.MembersOnly => VisibilityLevel.Members,
            _ => VisibilityLevel.Private
        };
    }
}
