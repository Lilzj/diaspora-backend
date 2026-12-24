using Diaspora.Contracts.Location.V1;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Location.Domain.Residency;
using Diaspora.Modules.Location.Observability;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Location.Application.Services;

/// <summary>
/// Applies a Trust decision to the residency projection.
/// <para>
/// Shared by all five verification event handlers rather than repeated in each. The
/// get-or-create and the out-of-order guard are the same in every one of them, and five
/// copies of an ordering check is four chances to omit it — which would let a retried
/// approval resurrect a revocation.
/// </para>
/// </summary>
public sealed class ResidencyProjector
{
    private readonly IVerifiedResidencyRepository _residencies;

    public ResidencyProjector(IVerifiedResidencyRepository residencies)
    {
        _residencies = residencies;
    }

    /// <summary>
    /// Records the decision, creating the projection row if this is the first news of it.
    /// </summary>
    /// <returns>True when the projection changed and a save is warranted.</returns>
    public async Task<bool> ApplyAsync(
        Guid userId,
        string countryCode,
        ResidencyVerificationState state,
        Guid? verificationId,
        DateTimeOffset decidedAt,
        DateTimeOffset observedAt,
        DateTimeOffset? expiresAt,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        var code = CountryCode.TryCreate(countryCode);

        if (code.IsFailure)
        {
            return false;
        }

        var user = UserId.From(userId);
        var residency = await _residencies.GetAsync(user, code.Value, cancellationToken);

        if (residency is null)
        {
            residency = VerifiedResidency.For(user, code.Value);
            await _residencies.AddAsync(residency, cancellationToken);
        }

        var changed = residency.Apply(
            state, verificationId, decidedAt, observedAt, expiresAt, reason);

        if (changed)
        {
            LocationTelemetry.ResidencyProjections.Add(
                1, new KeyValuePair<string, object?>("state", state.ToString()));
        }

        return changed;
    }

    /// <summary>
    /// Records that the residency rests on the member's other check on the same country (24 Dec 2026), whatever became of
    /// the one there is news of. The row names one check, so it used to go with either of them.
    /// </summary>
    /// <param name="decidedAt">When that news was made, and not when the other check was approved: it was true then.</param>
    /// <returns>True when the projection changed and a save is warranted.</returns>
    public Task<bool> RestOnAsync(
        Guid userId,
        string countryCode,
        StandingVerification other,
        DateTimeOffset decidedAt,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(other);

        return ApplyAsync(
            userId,
            countryCode,
            ResidencyVerificationState.Verified,
            other.VerificationId,
            decidedAt,
            observedAt,
            other.ExpiresAt,
            reason: null,
            cancellationToken);
    }

    /// <summary>
    /// Ends the wait on any other country the same check was about (23 Dec 2026). The member can name another one when
    /// they answer the reviewer, and nobody is going to decide about the first.
    /// </summary>
    /// <returns>True when the projection changed and a save is warranted.</returns>
    public async Task<bool> EndOtherWaitsAsync(
        Guid userId,
        string countryCode,
        Guid verificationId,
        DateTimeOffset answeredAt,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        var code = CountryCode.TryCreate(countryCode);

        if (code.IsFailure)
        {
            return false;
        }

        var changed = false;

        foreach (var residency in await _residencies.ListWaitingAsync(
            UserId.From(userId), verificationId, cancellationToken))
        {
            changed |= residency.CountryCode != code.Value
                && residency.Apply(
                    ResidencyVerificationState.Unverified, verificationId, answeredAt, observedAt);
        }

        return changed;
    }
}
