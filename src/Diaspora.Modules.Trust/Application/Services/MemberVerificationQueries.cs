using Diaspora.Modules.Trust.Domain;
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
}
