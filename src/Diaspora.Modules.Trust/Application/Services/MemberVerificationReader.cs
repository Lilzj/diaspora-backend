using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>
/// Trust's answer to <see cref="IMemberVerificationReader"/> (24 Dec 2026).
/// <para>
/// Read from the checks and not from the profile's grants: a grant names a kind, and a module needs the case, to know
/// it again when it is withdrawn.
/// </para>
/// </summary>
public sealed class MemberVerificationReader : IMemberVerificationReader
{
    private readonly IVerificationRequestRepository _verifications;
    private readonly IClock _clock;

    public MemberVerificationReader(IVerificationRequestRepository verifications, IClock clock)
    {
        _verifications = verifications;
        _clock = clock;
    }

    /// <exception cref="ArgumentException">
    /// Trust has no such kind of check. Answering "none stands" would hide a misspelt name for ever.
    /// </exception>
    public async Task<StandingVerification?> FindStandingAsync(
        Guid memberUserId, string verificationType, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(memberUserId, Guid.Empty);

        if (!Enum.TryParse<VerificationType>(verificationType, ignoreCase: true, out var type))
        {
            throw new ArgumentException(
                $"'{verificationType}' is not a kind of check that Trust knows.", nameof(verificationType));
        }

        var granted = await _verifications.ListGrantedAsync(
            UserId.From(memberUserId), _clock.UtcNow, cancellationToken);

        // One with a subject is on something they run, such as a provider.
        return granted
            .Where(check => check.Type == type && check.SubjectType is null)
            .LongestStanding()
            ?.AsStanding();
    }
}
