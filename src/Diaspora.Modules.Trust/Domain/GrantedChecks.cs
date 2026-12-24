namespace Diaspora.Modules.Trust.Domain;

/// <summary>
/// What a member's granted checks show between them, for when one of them is gone (24 Dec 2026).
/// <para>
/// Nobody is stopped from proving the same thing twice, with a renewed permit or a new passport. What they earned by it
/// goes with the last of those checks and not with the first.
/// </para>
/// </summary>
public static class GrantedChecks
{
    /// <summary>Those that show where the member lives, for one country.</summary>
    public static IEnumerable<VerificationRequest> ShowingResidencyIn(
        this IEnumerable<VerificationRequest> granted, string countryCode) =>
        granted.Where(check =>
            check.Type is VerificationType.Country or VerificationType.Residence
            && string.Equals(
                check.TargetCountry ?? check.ResidenceCountry, countryCode, StringComparison.OrdinalIgnoreCase));

    /// <summary>When they arrived, by the longest standing of these that says so. Null when none of them does.</summary>
    public static DateOnly? DateOfArrival(this IEnumerable<VerificationRequest> granted) =>
        granted.Where(check => check.ArrivalDate is not null).LongestStanding()?.ArrivalDate;

    /// <summary>
    /// The one that will stand longest, and of two that last as long, the one decided last. Null when there is none.
    /// </summary>
    public static VerificationRequest? LongestStanding(this IEnumerable<VerificationRequest> granted) =>
        granted
            .OrderByDescending(check => check.ExpiresAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(check => check.ReviewedAt ?? check.SubmittedAt)
            .FirstOrDefault();
}
