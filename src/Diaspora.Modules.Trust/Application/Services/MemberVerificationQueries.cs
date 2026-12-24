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
    /// The member's other approved country check on the country of the one being withdrawn (24 Dec 2026). Null when there
    /// is none, and when that one was of another kind.
    /// </summary>
    public static async Task<StandingVerification?> FindOtherCountryCheckAsync(
        this IVerificationRequestRepository verifications,
        VerificationRevokedDomainEvent withdrawn,
        CancellationToken cancellationToken)
    {
        if (withdrawn is not { Type: VerificationType.Country, TargetCountry: { } country })
        {
            return null;
        }

        var granted = await verifications.ListGrantedAsync(withdrawn.UserId, withdrawn.At, cancellationToken);

        return granted
            .ShowingResidencyIn(country)
            .Where(check => check.Id != withdrawn.RequestId && check.Type == VerificationType.Country)
            .LongestStanding()
            ?.AsStanding();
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
