namespace Diaspora.Modules.Recommendations.Domain.Candidates;

/// <summary>
/// All that a card shows of a subject, as the subject is now.
/// <para>
/// <b>Taken whole, so what is empty here is empty there</b>: a picture that was removed, a closing date that was
/// lifted. An event that carries only a part of this goes to the methods of
/// <see cref="RecommendationCandidate"/> on which null means "unchanged".
/// </para>
/// </summary>
public sealed record CandidateCard
{
    public required string Title { get; init; }

    public string? Summary { get; init; }

    public string? Slug { get; init; }

    /// <summary>An opaque Media reference. Never a URL — B5's rule.</summary>
    public string? MediaReference { get; init; }

    public string? CategoryKey { get; init; }

    public string? LanguageCode { get; init; }

    public string? CountryCode { get; init; }

    public string? RegionName { get; init; }

    public string? CityName { get; init; }

    public string? NeighborhoodName { get; init; }

    /// <summary>When it stops being recommendable. Null for a subject that has no such day.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
