using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.ValueObjects;
using Diaspora.Modules.Recommendations.Observability;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Projection;

/// <summary>
/// The one place a published contract becomes a candidate row.
/// <para>
/// <b>Every consumer routes through this, which is what keeps the projection consistent across
/// eleven verticals.</b> Fifty consumers each writing their own upsert would be fifty places where
/// "null means unchanged" could be got subtly wrong, and the symptom of getting it wrong — a field
/// blanked on an unrelated update — is invisible until somebody notices a vertical ranking badly.
/// </para>
/// <para>
/// <b>It is not a repository and deliberately does not look like one.</b> A repository would tempt a
/// consumer into loading a candidate, mutating it and saving it, which is the shape that admits the
/// merge mistakes above. This offers one operation for each thing an event can say of a subject:
/// that it is there, that it was edited, how popular it is, that somebody reviewed it, that it is featured
/// or no longer is, that it changed hands, that it is promoted or no longer is, that it is gone, and that it
/// is back.
/// </para>
/// <para>
/// <b>Only a publication says that a subject is there</b>, so only a publication goes through
/// <see cref="ProjectAsync"/>. What happens to a subject says nothing about whether anybody may find it, so
/// the rest leave a hidden candidate hidden.
/// </para>
/// </summary>
public sealed class CandidateProjector
{
    private readonly IRecommendationCandidateRepository _candidates;
    private readonly IGuidGenerator _guids;
    private readonly IErasedMemberCheck _erased;

    public CandidateProjector(
        IRecommendationCandidateRepository candidates, IGuidGenerator guids, IErasedMemberCheck erased)
    {
        _candidates = candidates;
        _guids = guids;
        _erased = erased;
    }

    /// <summary>
    /// Creates or refreshes a candidate from what an event carried.
    /// <para>
    /// Idempotent, which it has to be: integration event delivery is at-least-once, so the same
    /// publication arrives twice as a matter of course.
    /// </para>
    /// <para>
    /// <b>Refreshes only, when the event did not carry a title.</b> How often a guide was read, or what
    /// somebody thought of a provider, can arrive for a subject that was never published or was withdrawn
    /// so long ago that its candidate has been deleted. A candidate made from that would be a card with
    /// nothing on it.
    /// </para>
    /// </summary>
    /// <returns>The candidate, or null when there is none and the event could not name one.</returns>
    public async Task<RecommendationCandidate?> ProjectAsync(
        CandidateProjectionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.Title) &&
            await _candidates.FindAsync(request.TargetType, request.TargetId, cancellationToken) is null)
        {
            return null;
        }

        var candidate = await _candidates.GetOrProjectAsync(
            request.TargetType,
            request.TargetId,
            request.SourceModule,
            request.Title ?? string.Empty,
            cancellationToken);

        candidate.Describe(
            request.Title,
            request.Summary,
            request.Slug,
            request.MediaReference,
            request.CategoryKey,
            request.LanguageCode);

        candidate.Place(
            request.CountryCode, request.RegionName, request.CityName, request.NeighborhoodName);

        candidate.Attribute(request.OwnerUserId, request.IsVerified, request.IsFeatured);

        candidate.Rate(request.PopularityScore, request.QualityScore, request.EngagementCount);

        if (request.Visibility is { } visibility)
        {
            candidate.Restrict(visibility, request.MinimumTrustLevel ?? 0);
        }
        else if (request.MinimumTrustLevel is { } trustLevel)
        {
            candidate.Restrict(candidate.Visibility, trustLevel);
        }

        candidate.Schedule(request.PublishedAt, request.SourceUpdatedAt, request.ExpiresAt);

        if (request.ReplaceAttributes || request.Attributes.Count > 0)
        {
            candidate.SetAttributes(
                request.Attributes
                    .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Key))
                    .DistinctBy(attribute => (attribute.Kind, attribute.Key.Trim().ToLowerInvariant()))
                    .Select(attribute => CandidateAttribute.Create(
                        _guids.NewSequentialGuid(), attribute.Kind, attribute.Key)));
        }

        // A republication brings a withdrawn candidate back. Without this, a job closed and reopened
        // would stay invisible for as long as the row survived the pruning sweep.
        candidate.Reinstate();

        _candidates.Update(candidate);

        RecommendationTelemetry.CandidatesProjected.Add(
            1, new KeyValuePair<string, object?>("target_type", request.TargetType.ToString()));

        return candidate;
    }

    /// <summary>
    /// Records what a subject is called and when it ends, between one publication and the next.
    /// <para>
    /// Not through <see cref="ProjectAsync"/>, for the reason <see cref="ChangeOwnerAsync"/> gives. An
    /// edit does not say that anybody may find it, nor that it is new.
    /// </para>
    /// </summary>
    public async Task CorrectAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        string title,
        string slug,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        candidate.Describe(title: title, slug: slug);
        candidate.Schedule(expiresAt: expiresAt);

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Records how popular a subject is, between one publication and the next.
    /// <para>
    /// Not through <see cref="ProjectAsync"/>, for the reason <see cref="ChangeOwnerAsync"/> gives.
    /// People join an organization that is still a draft, and one that has closed itself to everybody
    /// else.
    /// </para>
    /// </summary>
    /// <param name="asOf">Makes it as new as this. Null leaves its age as it was.</param>
    public async Task RateAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        decimal popularityScore,
        long engagementCount,
        DateTimeOffset? asOf,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        candidate.Rate(popularityScore, engagementCount: engagementCount);
        candidate.Schedule(sourceUpdatedAt: asOf);

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Folds one more review into how good a subject is.
    /// <para>
    /// Not through <see cref="ProjectAsync"/>, for the reason <see cref="ChangeOwnerAsync"/> gives. People
    /// review what they used, and that can have been suspended since.
    /// </para>
    /// </summary>
    /// <param name="quality">What the review says of it, from 0 to 1.</param>
    /// <param name="weight">How far this one review moves it, from 0 to 1.</param>
    public async Task ReviewAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        decimal quality,
        decimal weight,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        candidate.Rate(
            qualityScore: decimal.Round(
                candidate.QualityScore + ((quality - candidate.QualityScore) * weight), 6),
            engagementCount: candidate.EngagementCount + 1);
        candidate.Schedule(sourceUpdatedAt: asOf);

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Brings back a subject that was withdrawn, as it was.
    /// <para>
    /// For a subject whose publication is announced once, and whose return is announced as something else.
    /// Nothing is made where there is no candidate: that message does not carry what a card shows.
    /// </para>
    /// </summary>
    public async Task ReinstateAsync(
        RecommendationTargetType targetType, Guid targetId, CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null || candidate.IsActive)
        {
            return;
        }

        candidate.Reinstate();

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Records that an editor chose a subject to be shown first, or no longer does.
    /// <para>
    /// Not through <see cref="ProjectAsync"/>, for the reason <see cref="ChangeOwnerAsync"/> gives. An editor
    /// arranges a page on which something hidden still has its place.
    /// </para>
    /// </summary>
    public async Task FeatureAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        bool isFeatured,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        candidate.Attribute(ownerUserId: null, isFeatured: isFeatured);
        candidate.Schedule(sourceUpdatedAt: asOf);

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Records that a subject is somebody else's now, between one publication and the next.
    /// <para>
    /// Not through <see cref="ProjectAsync"/>, which takes whatever it is told for a publication. It
    /// would bring back a candidate that had been withdrawn, and add a titleless one for a subject
    /// that has never been published.
    /// </para>
    /// </summary>
    public async Task ChangeOwnerAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        UserId ownerUserId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ownerUserId);

        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        candidate.Attribute(ownerUserId);

        _candidates.Update(candidate);
    }

    /// <summary>
    /// Records a paid placement the Financial Platform activated over a subject.
    /// <para>
    /// <b>Finds rather than projects, and does nothing when there is no candidate.</b> A placement may
    /// be bought over a subject this module has never projected — B15's subject vocabulary spans ten
    /// types and several of them, a community or an update among them, may not be recommendable at
    /// all. Creating a row here would put a titleless candidate in the pool whose only distinguishing
    /// property is that somebody paid for it, which is the one candidate that must never be invented.
    /// </para>
    /// </summary>
    /// <returns>Whether a candidate existed and was promoted.</returns>
    public async Task<bool> PromoteAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        decimal weight,
        DateTimeOffset? until,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return false;
        }

        candidate.Promote(weight, until);

        _candidates.Update(candidate);

        RecommendationTelemetry.CandidatesPromoted.Add(
            1, new KeyValuePair<string, object?>("target_type", targetType.ToString()));

        return true;
    }

    /// <summary>
    /// Ends a paid placement over a subject.
    /// <para>
    /// Silent when there is no candidate, for the same reason <see cref="WithdrawAsync"/> is: there is
    /// nothing to end. Idempotent, which matters more here than elsewhere — B15's sweep and its
    /// subject-retirement consumers can both end one placement, so the same end arrives twice as a
    /// matter of course.
    /// </para>
    /// </summary>
    /// <returns>Whether a candidate existed and had its promotion ended.</returns>
    public async Task<bool> EndPromotionAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return false;
        }

        candidate.EndPromotion();

        _candidates.Update(candidate);

        RecommendationTelemetry.PromotionsEnded.Add(
            1, new KeyValuePair<string, object?>("target_type", targetType.ToString()));

        return true;
    }

    /// <summary>
    /// Marks a candidate unrecommendable.
    /// <para>
    /// Does nothing when the candidate was never projected, which is the normal case for a module
    /// that publishes a withdrawal for something published before this module existed. Silence is
    /// correct: there is nothing to withdraw.
    /// </para>
    /// <para>
    /// <b>Deletes it instead when its owner has been erased (23 Dec 2026).</b> A withdrawn candidate keeps
    /// its title and summary for a while in case the subject comes back, and an erased member's will not.
    /// Asked here as well as in this module's own erasure, because an erasure takes a member's pages down by
    /// publishing that it did, and those events arrive after this module's part of it has run.
    /// </para>
    /// </summary>
    public async Task WithdrawAsync(
        RecommendationTargetType targetType,
        Guid targetId,
        CancellationToken cancellationToken = default)
    {
        var candidate = await _candidates.FindAsync(targetType, targetId, cancellationToken);

        if (candidate is null)
        {
            return;
        }

        if (candidate.OwnerUserId is { } owner &&
            await _erased.IsErasedAsync(owner.Value, cancellationToken))
        {
            _candidates.Purge(candidate);
        }
        else
        {
            candidate.Withdraw();

            _candidates.Update(candidate);
        }

        RecommendationTelemetry.CandidatesWithdrawn.Add(
            1, new KeyValuePair<string, object?>("target_type", targetType.ToString()));
    }
}
