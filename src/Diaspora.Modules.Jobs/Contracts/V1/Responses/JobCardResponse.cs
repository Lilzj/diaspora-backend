namespace Diaspora.Modules.Jobs.Contracts.V1.Responses;

/// <summary>
/// One job in a list — search results, browse, saved, recommendations.
/// <para>
/// <b>Deliberately much smaller than the detail response.</b> A results page of twenty cards that
/// carried twenty full adverts would be several hundred kilobytes to render twenty titles, on a
/// connection this platform's members frequently pay for by the megabyte.
/// </para>
/// <para>
/// The three fields a general job board would omit are here on purpose:
/// <see cref="OffersVisaSponsorship"/>, <see cref="WorkplaceType"/> and
/// <see cref="IsEmployerVerified"/>. They are what a diaspora candidate scans a list for, and
/// making them open the detail page to find out is what makes a job board exhausting to use.
/// </para>
/// </summary>
public sealed record JobCardResponse
{
    public required Guid JobId { get; init; }

    public required string Slug { get; init; }

    public required string Title { get; init; }

    public required string Summary { get; init; }

    public required Guid EmployerId { get; init; }

    public required string EmployerName { get; init; }

    public Guid? EmployerLogoMediaId { get; init; }

    public required bool IsEmployerVerified { get; init; }

    /// <summary>Whether the employer is an agency rather than the hirer. Candidates should know.</summary>
    public required bool IsIntermediary { get; init; }

    public required string CategoryKey { get; init; }

    public required string JobType { get; init; }

    public required string ExperienceLevel { get; init; }

    public required string CountryCode { get; init; }

    /// <summary>The most specific place the posting named. What the card actually prints.</summary>
    public required string LocationLabel { get; init; }

    /// <summary>
    /// The employer's pin, in WGS84 degrees. Null when none was given.
    /// <para>
    /// The pin the posting's detail already carries, on the card because a map places search
    /// results and a result that cannot say where it is cannot be placed (RMD-007).
    /// </para>
    /// </summary>
    public double? Latitude { get; init; }

    /// <inheritdoc cref="Latitude"/>
    public double? Longitude { get; init; }

    public required string WorkplaceType { get; init; }

    public required bool IsRemote { get; init; }

    public required bool OffersVisaSponsorship { get; init; }

    public required bool OffersRelocationAssistance { get; init; }

    public required JobSalaryResponse Salary { get; init; }

    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>The top few skill names, for chips. Not the whole list.</summary>
    public required IReadOnlyList<string> Skills { get; init; }

    public required string Status { get; init; }

    public required bool IsFeatured { get; init; }

    public required bool IsVerified { get; init; }

    public DateTimeOffset? PublishedAt { get; init; }

    public DateTimeOffset? ClosingAt { get; init; }

    /// <summary>"Simple" (short one-off work, answered with "I'm interested") or "Standard".</summary>
    public string PostingMode { get; init; } = "Standard";

    /// <summary>The day the work starts, for a job with a schedule.</summary>
    public DateOnly? StartsOn { get; init; }

    /// <summary>How long the work lasts, in <see cref="LengthUnit"/>.</summary>
    public int? LengthAmount { get; init; }

    /// <summary>"Hours" or "Days".</summary>
    public string? LengthUnit { get; init; }

    /// <summary>Places advertised, and those still open: "1 of 2 places left".</summary>
    public int VacancyCount { get; init; } = 1;

    public int RemainingVacancies { get; init; } = 1;

    public required int ApplicationCount { get; init; }

    /// <summary>Whether this viewer has applied. Null when anonymous.</summary>
    public bool? HasApplied { get; init; }

    public bool? IsSaved { get; init; }

    /// <summary>
    /// Whether this viewer belongs to the posting's employer, so the card offers to manage the
    /// job rather than apply to it. Null when anonymous or not worked out on this surface.
    /// </summary>
    public bool? CanManage { get; init; }

    /// <summary>Whether our team has hidden it. Said only to those who manage it.</summary>
    public bool IsHeldByStaff { get; init; }

    /// <summary>Why this was recommended, on a recommendations surface. Null elsewhere.</summary>
    public string? RecommendationReason { get; init; }
}
