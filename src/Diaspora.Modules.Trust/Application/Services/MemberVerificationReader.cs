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
    private readonly IPageVerifications _pages;
    private readonly IClock _clock;

    public MemberVerificationReader(
        IVerificationRequestRepository verifications, IPageVerifications pages, IClock clock)
    {
        _verifications = verifications;
        _pages = pages;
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

        return granted.OnTheMember(type).LongestStanding()?.AsStanding();
    }

    public async Task<bool> IsVerifiedAsync(Guid memberUserId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(memberUserId, Guid.Empty);

        var granted = await _verifications.ListGrantedAsync(
            UserId.From(memberUserId), _clock.UtcNow, cancellationToken);

        return granted.Any(check => check.Type.VerifiesTheMember());
    }

    public async Task<StandingVerification?> FindStandingOnPageAsync(
        Guid subjectId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(subjectId, Guid.Empty);

        var granted = await _pages.ListGrantedOnAsync(subjectId, _clock.UtcNow, cancellationToken);

        return granted.BehindThePage().LongestStanding()?.AsStanding();
    }
}
