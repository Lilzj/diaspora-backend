using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Location.V1;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Errors;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Modules.Community.Domain.Visibility;
using Diaspora.Modules.Community.Extensibility.Visibility;
using Diaspora.Modules.Community.Integration;
using Diaspora.Modules.Location.Integration;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Answers whether a reader may see a piece of content.
/// <para>
/// The one place the question is answered, for B6's own content and for every module that
/// consumes <see cref="ICommunityVisibilityService"/>. Everything else — feeds, permalinks,
/// comment threads, bookmarks — routes here, which is what makes it possible to state that a
/// private post is private everywhere rather than in most places.
/// </para>
/// </summary>
public sealed class VisibilityService : ICommunityVisibilityService
{
    private readonly VisibilityEvaluatorRegistry _evaluators;
    private readonly ViewerContextResolver _viewers;
    private readonly IVisibilityRuleRepository _rules;
    private readonly ILocationDirectory _location;
    private readonly ICurrentUser _currentUser;
    private readonly ILeavingMembers _leaving;

    public VisibilityService(
        VisibilityEvaluatorRegistry evaluators,
        ViewerContextResolver viewers,
        IVisibilityRuleRepository rules,
        ILocationDirectory location,
        ICurrentUser currentUser,
        ILeavingMembers leaving)
    {
        _evaluators = evaluators;
        _viewers = viewers;
        _rules = rules;
        _location = location;
        _currentUser = currentUser;
        _leaving = leaving;
    }

    /// <summary>
    /// Whether the caller may open a post. Its page, its pictures, the comments under it, reactions, saves and shares
    /// ask this.
    /// <para>
    /// Taken down by a moderation case, its author still reads it (to fix it, or to appeal), and so do the staff
    /// deciding about it; for everybody else it is not there. Until 7 Nov 2026 the permalink ignored the status,
    /// so a hidden or removed post stayed readable by anyone in its audience who had the link. A draft, and one
    /// whose author waits for their account to be deleted (23 Dec 2026), are out of sight in the same way.
    /// </para>
    /// <para>After that its audience decides.</para>
    /// </summary>
    public async Task<Result> RequirePostReadAsync(
        CommunityPost post, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(post);

        var viewer = await _viewers.ResolveAsync(cancellationToken);

        if ((post.Status is PostStatus.Draft or PostStatus.Hidden or PostStatus.Removed
                || (await _leaving.ListAsync(cancellationToken)).Hide(post))
            && viewer.UserId != post.AuthorId
            && !_currentUser.Permissions.Contains(CommunityPermissions.ModerationRead, StringComparer.Ordinal))
        {
            return Result.Failure(CommunityErrors.PostNotFound);
        }

        var visible = await CanViewAsync(
            post.Reference,
            post.AuthorId.Value,
            post.Audience,
            viewer,
            post.Location.CountryCode,
            post.Location.AreaId,
            post.Location.HierarchyPath,
            post.Location.Latitude,
            post.Location.Longitude,
            cancellationToken);

        return visible ? Result.Success() : Result.Failure(CommunityErrors.VisibilityDenied);
    }

    public async Task<bool> CanViewAsync(
        ContentReference content,
        Guid authorId,
        ContentAudience audience,
        UserId? viewerId,
        CancellationToken cancellationToken = default)
    {
        var viewer = await _viewers.ResolveAsync(cancellationToken);

        return _evaluators.IsVisible(await BuildAsync(content, authorId, audience, viewer, cancellationToken));
    }

    public async Task<IReadOnlySet<string>> FilterVisibleAsync(
        IReadOnlyCollection<(ContentReference Content, Guid AuthorId, ContentAudience Audience)> items,
        UserId? viewerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(items);

        var viewer = await _viewers.ResolveAsync(cancellationToken);
        var visible = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (content, authorId, audience) in items)
        {
            var request = await BuildAsync(content, authorId, audience, viewer, cancellationToken);

            if (_evaluators.IsVisible(request))
            {
                visible.Add(content.Key);
            }
        }

        return visible;
    }

    public async Task<IReadOnlyCollection<VisibilityLevel>> ResolveAllowedLevelsAsync(
        UserId? viewerId, CancellationToken cancellationToken = default) =>
        ViewerContextResolver.AllowedLevels(await _viewers.ResolveAsync(cancellationToken));

    /// <summary>The context-bearing overload the module's own handlers use.</summary>
    public async Task<bool> CanViewAsync(
        ContentReference content,
        Guid authorId,
        ContentAudience audience,
        ViewerContext viewer,
        string? contentCountryCode = null,
        Guid? contentAreaId = null,
        string? contentHierarchyPath = null,
        double? contentLatitude = null,
        double? contentLongitude = null,
        CancellationToken cancellationToken = default)
    {
        var request = await BuildAsync(
            content, authorId, audience, viewer, cancellationToken,
            contentCountryCode, contentAreaId, contentHierarchyPath,
            contentLatitude, contentLongitude);

        return _evaluators.IsVisible(request);
    }

    private async Task<VisibilityRequest> BuildAsync(
        ContentReference content,
        Guid authorId,
        ContentAudience audience,
        ViewerContext viewer,
        CancellationToken cancellationToken,
        string? contentCountryCode = null,
        Guid? contentAreaId = null,
        string? contentHierarchyPath = null,
        double? contentLatitude = null,
        double? contentLongitude = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(audience);

        var effective = audience;

        // A custom audience resolves to its stored rule's base level before evaluation. A rule
        // that has been deleted collapses to Private rather than to Public — the safe direction
        // for a missing rule is nobody, not everybody.
        if (audience.Level == VisibilityLevel.Custom && audience.RuleId is { } ruleId)
        {
            var rule = await _rules.GetAsync(ruleId, cancellationToken);

            effective = rule is null
                ? ContentAudience.Private
                : ContentAudience.FromLevel(rule.BaseLevel);
        }

        return new VisibilityRequest
        {
            Content = content,
            AuthorId = authorId,
            Audience = effective,
            ViewerId = viewer.UserId,
            ViewerIsVerified = viewer.IsVerified,
            ViewerVerifiedCountries = viewer.VerifiedCountries,
            ViewerCountryCode = viewer.CountryCode,
            ViewerAreaId = viewer.AreaId,
            ViewerHierarchyPath = viewer.HierarchyPath,
            ViewerFollowsAuthor = viewer.FollowedMemberIds.Contains(authorId),
            IsBlocked = viewer.BlockedMemberIds.Contains(authorId),
            ViewerTier = viewer.Tier,
            ContentCountryCode = contentCountryCode,
            ContentAreaId = contentAreaId,
            ContentHierarchyPath = contentHierarchyPath,
            ContentLatitude = contentLatitude,
            ContentLongitude = contentLongitude,
            ViewerLatitude = viewer.Latitude,
            ViewerLongitude = viewer.Longitude,
            ViewerDistanceKm = Distance(viewer.Latitude, viewer.Longitude, contentLatitude, contentLongitude)
        };
    }

    /// <summary>
    /// The great-circle distance Location measures, or null when either side has no valid point.
    /// Public so the feed applies the same measurement to a page of neighbourhood posts.
    /// </summary>
    public double? Distance(
        double? fromLatitude, double? fromLongitude, double? toLatitude, double? toLongitude)
    {
        if (fromLatitude is not { } fromLat || fromLongitude is not { } fromLng
            || toLatitude is not { } toLat || toLongitude is not { } toLng)
        {
            return null;
        }

        var from = GeoCoordinate.TryCreate(fromLat, fromLng);
        var to = GeoCoordinate.TryCreate(toLat, toLng);

        return from.IsSuccess && to.IsSuccess
            ? _location.DistanceBetween(from.Value, to.Value).Kilometers
            : null;
    }
}
