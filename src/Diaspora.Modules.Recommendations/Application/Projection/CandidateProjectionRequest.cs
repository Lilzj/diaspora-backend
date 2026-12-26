using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Projection;

/// <summary>
/// What a consumer wants projected into the candidate table.
/// <para>
/// <b>What a card shows is taken whole once there is a title, and not at all without one</b>: see
/// <see cref="Card"/>. A publication names the subject and says how it is, so a field it leaves empty is
/// empty.
/// </para>
/// <para>
/// <b>Everything else is optional and null means "unchanged".</b> Who owns a subject, how popular it is and who
/// may see it arrive on several contracts, and one that is silent about the owner does not say that there is
/// none.
/// </para>
/// <para>
/// <b>The three required fields are the identity and the source.</b> Everything else is enrichment
/// that some contract will carry and others will not — which is exactly why a consumer supplies what
/// its own event happens to know and nothing more.
/// </para>
/// </summary>
public sealed record CandidateProjectionRequest
{
    public required RecommendationTargetType TargetType { get; init; }

    public required Guid TargetId { get; init; }

    /// <summary>Which module published the contract this was projected from.</summary>
    public required string SourceModule { get; init; }

    public string? Title { get; init; }

    public string? Summary { get; init; }

    public string? Slug { get; init; }

    /// <summary>An opaque Media reference. Never a URL — B5's rule.</summary>
    public string? MediaReference { get; init; }

    public string? CategoryKey { get; init; }

    public string? CountryCode { get; init; }

    public string? RegionName { get; init; }

    public string? CityName { get; init; }

    public string? NeighborhoodName { get; init; }

    public string? LanguageCode { get; init; }

    public UserId? OwnerUserId { get; init; }

    /// <summary>
    /// Whose check says how far this can be relied on, and how that check stood when the message was written. It sets
    /// <see cref="QualityScore"/> as well. Null for what nobody's check is about, such as a guide.
    /// </summary>
    public PublisherStatement? Publisher { get; init; }

    public bool? IsFeatured { get; init; }

    /// <summary>0–1, normalised by the consumer against its own vertical.</summary>
    public decimal? PopularityScore { get; init; }

    /// <summary>0–1. How much the platform can vouch for it.</summary>
    public decimal? QualityScore { get; init; }

    public long? EngagementCount { get; init; }

    public CandidateVisibility? Visibility { get; init; }

    public int? MinimumTrustLevel { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    public DateTimeOffset? SourceUpdatedAt { get; init; }

    /// <summary>When it stops being recommendable — a closing date, an event's start.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>All that a card shows. Null when there is no title to put on it.</summary>
    public CandidateCard? Card =>
        string.IsNullOrWhiteSpace(Title)
            ? null
            : new CandidateCard
            {
                Title = Title,
                Summary = Summary,
                Slug = Slug,
                MediaReference = MediaReference,
                CategoryKey = CategoryKey,
                LanguageCode = LanguageCode,
                CountryCode = CountryCode,
                RegionName = RegionName,
                CityName = CityName,
                NeighborhoodName = NeighborhoodName,
                ExpiresAt = ExpiresAt
            };

    /// <summary>Tags, skills and amenities, in the shared interest vocabulary.</summary>
    public IReadOnlyList<(InterestKind Kind, string Key)> Attributes { get; init; } = [];

    /// <summary>
    /// Replaces the attribute set rather than merging into it.
    /// <para>
    /// False by default, because most events carry no attributes at all and a merge that treated
    /// silence as "remove everything" would strip a job of its skills every time its title changed.
    /// </para>
    /// </summary>
    public bool ReplaceAttributes { get; init; }
}
