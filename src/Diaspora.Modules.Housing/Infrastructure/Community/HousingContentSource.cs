using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Housing.Infrastructure.Community;

/// <summary>
/// Makes properties commentable, reactable, reportable and bookmarkable, through B6.
/// <para>
/// <b>This one class is the whole of what B11 pays to get Community's social surface.</b>
/// <see cref="CommunityContentType.Housing"/> has existed in B6's own enum since it shipped, so the
/// type is claimed rather than invented. Registering it means questions under a listing, reactions,
/// community reports and bookmarks all work, and B11 wrote no social code at all.
/// </para>
/// <para>
/// <b>"Is it still available?" is the single most-asked question on any housing listing</b>, and it
/// is exactly what a comment thread is for. Building a bespoke enquiry feature would have meant
/// reimplementing moderation, reporting and notification for it.
/// </para>
/// <para>
/// <b>Community's reports and this module's are different things, deliberately.</b> A B6 report is
/// about content — an abusive question under a listing. A <c>HousingReport</c> is about a property:
/// the advert is a scam, the flat is already let, the photographs are of somewhere else. They are
/// triaged by different people against different evidence, and one queue would bury the rental
/// fraud under fifty rude comments.
/// </para>
/// <para>
/// <b>Visibility is narrowed, never widened.</b> B6 takes the descriptor's audience as a ceiling,
/// so an unlisted or draft property must not be described as public — that would let a comment on
/// it surface in a feed with no business showing it.
/// </para>
/// </summary>
public sealed class HousingContentSource : ICommentableContentSource
{
    private readonly IHousingListingRepository _listings;
    private readonly ILandlordProfileRepository _landlords;
    private readonly HousingAuthorizationService _authorization;
    private readonly ILeavingMembers _leaving;

    public HousingContentSource(
        IHousingListingRepository listings,
        ILandlordProfileRepository landlords,
        HousingAuthorizationService authorization,
        ILeavingMembers leaving)
    {
        _listings = listings;
        _landlords = landlords;
        _authorization = authorization;
        _leaving = leaving;
    }

    public CommunityContentType ContentType => CommunityContentType.Housing;

    public async Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default) =>
        await _listings.GetForReadAsync(HousingListingId.From(contentId), cancellationToken) is { } listing
        && await _authorization.CanOpenAsync(listing, cancellationToken);

    public async Task<ContentDescriptor?> DescribeAsync(
        Guid contentId, CancellationToken cancellationToken = default)
    {
        var listing = await _listings.GetForReadAsync(
            HousingListingId.From(contentId), cancellationToken);

        if (listing is null)
        {
            return null;
        }

        var landlord = await _landlords.GetForReadAsync(listing.LandlordId, cancellationToken);

        return Describe(listing, landlord, await _leaving.ListAsync(cancellationToken));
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

        // One batched read for the listings and one for their landlords, rather than a pair per
        // identifier. Community batches its own calls, so this is bounded by a page.
        var listings = await _listings.GetManyAsync(
            [.. contentIds.Distinct().Select(HousingListingId.From)], cancellationToken);

        var landlords = await _landlords.GetManyAsync(
            [.. listings.Select(listing => listing.LandlordId).Distinct()], cancellationToken);

        var leaving = await _leaving.ListAsync(cancellationToken);

        foreach (var listing in listings)
        {
            described[listing.Id.Value] =
                Describe(listing, landlords.GetValueOrDefault(listing.LandlordId), leaving);
        }

        return described;
    }

    // ApplyModerationAsync is deliberately not implemented (7 Nov 2026). Staff act on a property
    // only through a Trust moderation case, carried out by HousingListingModerationTarget with the
    // real moderator recorded; this hook recorded the listing's creator as the moderator.

    private static ContentDescriptor Describe(
        HousingListing listing, LandlordProfile? landlord, IReadOnlyList<UserId> leaving) => new()
    {
        Reference = ContentReference.Create(
            CommunityContentType.Housing, listing.Id.Value),

        // The member behind the landlord profile, because Community's model is about people. The
        // property belongs to the profile; the author of the content is whoever owns it.
        AuthorId = landlord?.OwnerUserId.Value ?? listing.CreatedByUserId.Value,
        Title = listing.Title.Value,

        // Nobody can open one whose landlord is waiting for their account to be deleted, so nobody asks a
        // question under it, saves it or shares it.
        Exists = !listing.IsDeleted && (landlord is null || !leaving.Contains(landlord.OwnerUserId)),
        Visibility = ToCommunityVisibility(listing),
        CountryCode = listing.Location.CountryCode,
        AreaId = listing.Location.NeighborhoodAreaId,

        // An occupied or withdrawn property stops taking questions: an answer nobody will act on is
        // worse than no comment box. A live one takes them, because "is it still available" is the
        // single most common thing a member wants to ask.
        AcceptsComments = HousingListingStatusTransitions.IsPubliclyVisible(listing.Status)
            && listing.Status != HousingListingStatus.Occupied
            && listing.ModerationState is HousingModerationState.Clear
                or HousingModerationState.Flagged
    };

    /// <summary>
    /// Projects B11's audience onto B6's, narrowing wherever the two do not line up.
    /// <para>
    /// B6's vocabulary has no <c>Unlisted</c>, so a link-shared property maps to its members-only
    /// band rather than to <c>Public</c>. Erring outward here would surface an unpublished
    /// property's questions in a public feed, which is a privacy failure rather than a rendering
    /// bug — and a draft is private regardless of what its visibility field says.
    /// </para>
    /// </summary>
    private static VisibilityLevel ToCommunityVisibility(HousingListing listing)
    {
        if (!HousingListingStatusTransitions.IsPubliclyVisible(listing.Status))
        {
            return VisibilityLevel.Private;
        }

        return listing.Visibility switch
        {
            HousingVisibility.Public => VisibilityLevel.Public,
            HousingVisibility.Unlisted => VisibilityLevel.Members,
            _ => VisibilityLevel.Private
        };
    }
}
