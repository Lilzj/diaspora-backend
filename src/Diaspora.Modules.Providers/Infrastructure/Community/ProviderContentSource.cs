using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;

namespace Diaspora.Modules.Providers.Infrastructure.Community;

/// <summary>
/// Makes providers commentable, reactable, reportable and bookmarkable, through B6.
/// <para>
/// <b>This one class is the whole of what B7 pays to get Community's social surface.</b> The
/// brief tells B7 to consume Community for mentions, bookmarks, recommendations, reviews and
/// moderation rather than reimplementing them, and B6's contract freeze publishes exactly this
/// seam for exactly that purpose. Registering it means the client's <c>ReportModal</c> with
/// <c>contentType="Listing"</c> works, comments on a provider work, and the saved-collections
/// screen keeps one store — none of which required a line of social code here.
/// </para>
/// <para>
/// <c>CommunityContentType.Listing</c> is claimed rather than invented: B6 reserved the value,
/// with the comment "A service provider listing", before this module existed. Two modules
/// claiming one content type fails startup, which is why the claim is worth stating.
/// </para>
/// <para>
/// <b>Describes only; it no longer moderates (7 Nov 2026).</b> Its moderation hook suspended the
/// provider on a Community hide with a stock reason and nobody recorded, and archived it on a
/// rejection, which the owner could undo by publishing again and which retired its paid placements.
/// Staff now act on a provider only through its Trust case, carried out by
/// <c>ProviderModerationTarget</c> with the real moderator and their note.
/// </para>
/// <para>
/// <b>Visibility is narrowed, never widened.</b> B6 takes the descriptor's audience as a ceiling,
/// so a provider that is unlisted or private must not be described as public — that would let a
/// comment on it surface in a feed that has no business showing it.
/// </para>
/// </summary>
public sealed class ProviderContentSource : ICommentableContentSource
{
    private readonly IProviderRepository _providers;
    private readonly IProviderMembership _membership;
    private readonly ProviderAuthorizationService _authorization;

    public ProviderContentSource(
        IProviderRepository providers,
        IProviderMembership membership,
        ProviderAuthorizationService authorization)
    {
        _providers = providers;
        _membership = membership;
        _authorization = authorization;
    }

    public CommunityContentType ContentType => CommunityContentType.Listing;

    public async Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default) =>
        await _providers.GetForReadAsync(ProviderId.From(contentId), cancellationToken) is { } provider
        && await _authorization.CanOpenAsync(provider, cancellationToken);

    public async Task<ContentDescriptor?> DescribeAsync(
        Guid contentId, CancellationToken cancellationToken = default)
    {
        var provider = await _providers.GetForReadAsync(
            ProviderId.From(contentId), cancellationToken);

        return provider is null
            ? null
            : Describe(provider, await _membership.FindHiddenByLeavingAsync([contentId], cancellationToken));
    }

    public async Task<IReadOnlyDictionary<Guid, ContentDescriptor>> DescribeManyAsync(
        IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);

        if (contentIds.Count == 0)
        {
            return new Dictionary<Guid, ContentDescriptor>();
        }

        var providers = await _providers.GetManyAsync(
            contentIds.Select(ProviderId.From).ToList(), cancellationToken);

        var hidden = await _membership.FindHiddenByLeavingAsync(contentIds, cancellationToken);

        return providers.ToDictionary(provider => provider.Id.Value, provider => Describe(provider, hidden));
    }

    private static ContentDescriptor Describe(Provider provider, IReadOnlySet<Guid> hidden) => new()
    {
        Reference = ContentReference.Create(CommunityContentType.Listing, provider.Id.Value),
        AuthorId = provider.PrimaryOwnerId.Value,
        Title = provider.Name.Value,

        // Nobody can open one whose people are waiting for their account to be deleted, so nobody asks a
        // question under it, saves it or shares it.
        Exists = !provider.IsDeleted
            && provider.Status != ProviderStatus.Archived
            && !hidden.Contains(provider.Id.Value),
        Visibility = ToCommunityVisibility(provider),
        CountryCode = provider.Location.CountryCode,
        AreaId = provider.Location.AreaId,

        // A suspended or archived provider stops taking comments. A paused one does not: a
        // restaurant closed for August is still a business people have things to say about.
        AcceptsComments = provider.Status
            is ProviderStatus.Active or ProviderStatus.Paused or ProviderStatus.Closed
    };

    /// <summary>
    /// Projects B7's audience onto B6's, narrowing wherever the two do not line up.
    /// <para>
    /// B6's vocabulary has no <c>Unlisted</c> and no notion of an area-scoped audience, so both
    /// map to its narrowest sensible equivalent rather than to <c>Public</c>. Erring outward here
    /// would surface a private provider's comments in a public feed, which is a privacy failure
    /// rather than a rendering bug.
    /// </para>
    /// </summary>
    private static VisibilityLevel ToCommunityVisibility(Provider provider) =>
        provider.Visibility.Level switch
        {
            ProviderVisibilityLevel.Public => VisibilityLevel.Public,
            ProviderVisibilityLevel.Members => VisibilityLevel.Members,
            ProviderVisibilityLevel.CountryCommunity => VisibilityLevel.Country,
            ProviderVisibilityLevel.AreaOnly => VisibilityLevel.Neighborhood,
            _ => VisibilityLevel.Private
        };
}
