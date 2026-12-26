using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>What still verifies a member once one of their checks does not.</summary>
internal static class MemberVerificationQueries
{
    /// <summary>
    /// Whether the member holds a check, other than this one, that verifies them.
    /// <para>
    /// Read from the checks and not from the profile's grants. The profile keeps one entry for each kind, so it
    /// cannot tell one country from two, and a check that has run out stays on it until something takes it off.
    /// </para>
    /// </summary>
    public static async Task<bool> IsVerifiedByAnotherAsync(
        this IVerificationRequestRepository verifications,
        UserId userId,
        VerificationRequestId except,
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        var granted = await verifications.ListGrantedAsync(userId, asOf, cancellationToken);

        return granted.Any(check => check.Id != except && check.Type.VerifiesTheMember());
    }

    /// <summary>
    /// The member's other approved country check on the same country, as things were when this happened (24 Dec 2026).
    /// Null when there is none, and for news of another kind of check.
    /// </summary>
    public static async Task<StandingVerification?> FindOtherCountryCheckAsync(
        this IVerificationRequestRepository verifications,
        IVerificationNews news,
        CancellationToken cancellationToken)
    {
        if (news is not { Type: VerificationType.Country, TargetCountry: { } country })
        {
            return null;
        }

        var granted = await verifications.ListGrantedAsync(news.UserId, news.At, cancellationToken);

        return granted
            .ShowingResidencyIn(country)
            .Where(check => check.Id != news.RequestId && check.Type == VerificationType.Country)
            .LongestStanding()
            ?.AsStanding();
    }

    /// <summary>
    /// As above for a check that was just approved, and only one that lasts longer: an appeal can give back a check that
    /// ends sooner than the one approved meanwhile.
    /// </summary>
    public static async Task<StandingVerification?> FindLongerCountryCheckAsync(
        this IVerificationRequestRepository verifications,
        VerificationApprovedDomainEvent approved,
        CancellationToken cancellationToken)
    {
        var other = await verifications.FindOtherCountryCheckAsync(approved, cancellationToken);

        return approved.ExpiresAt is { } end && (other?.ExpiresAt is null || other.ExpiresAt > end) ? other : null;
    }

    /// <summary>A granted check as the other modules are told of it.</summary>
    public static StandingVerification AsStanding(this VerificationRequest check) =>
        new()
        {
            VerificationId = check.Id.Value,
            VerificationType = check.Type.ToString(),
            ApprovedAt = check.ReviewedAt ?? check.SubmittedAt,
            ExpiresAt = check.ExpiresAt
        };
}
