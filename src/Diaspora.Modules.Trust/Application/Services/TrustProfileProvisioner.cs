using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>
/// Gets a member's trust and reputation profiles, creating them on first contact.
/// <para>
/// Trust deliberately does not subscribe to <c>UserRegistered</c> to pre-create profiles.
/// Doing so would mean every account that never touches a trust feature still carries two
/// rows, and — more importantly — it would make Trust's data depend on having observed an
/// Identity event, so a replayed or missed event leaves a member permanently unable to
/// verify. Creating on demand is idempotent and needs no delivery guarantee.
/// </para>
/// <para>
/// <b>Never for an erased member (21 Dec 2026).</b> "On first contact" includes the events an erasure
/// sets off — content removed, an access state changed — which reach Trust after its own erasure has
/// run, and every reputation consumer calls this before it scores. So an erased member is answered with
/// a profile that is never stored: a caller reading it sees a member on nothing, a caller changing it
/// changes nothing, and no profile, reputation or "Joined Diaspora" entry is made for somebody who has
/// gone. A profile that already exists is returned as it always was, with one exception.
/// </para>
/// <para>
/// <b>What an erasure leaves is not written to (23 Dec 2026).</b> The one profile that outlives its member records
/// a finding against them and nothing else. A late event must not raise it, lower it or give it a badge, so a
/// profile that records a finding is asked about too. Every other member costs no second question.
/// </para>
/// </summary>
public sealed class TrustProfileProvisioner
{
    private readonly ITrustProfileRepository _profiles;
    private readonly IReputationProfileRepository _reputations;
    private readonly ITrustEventRepository _timeline;
    private readonly IErasedMemberCheck _erased;
    private readonly IClock _clock;

    public TrustProfileProvisioner(
        ITrustProfileRepository profiles,
        IReputationProfileRepository reputations,
        ITrustEventRepository timeline,
        IErasedMemberCheck erased,
        IClock clock)
    {
        _profiles = profiles;
        _reputations = reputations;
        _timeline = timeline;
        _erased = erased;
        _clock = clock;
    }

    /// <summary>The member's trust profile, created if this is their first trust action.</summary>
    public async Task<TrustProfile> GetOrCreateAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userId);

        var existing = await _profiles.GetByUserAsync(userId, cancellationToken);
        if (existing is { RecordsAFinding: false })
        {
            return existing;
        }

        var now = _clock.UtcNow;
        var profile = TrustProfile.Open(userId, now);

        // Answered and never stored. See the class summary.
        if (await _erased.IsErasedAsync(userId.Value, cancellationToken))
        {
            return profile;
        }

        if (existing is not null)
        {
            return existing;
        }

        await _profiles.AddAsync(profile, cancellationToken);

        // The first entry on the member's trust journey. The client's seeded store opens
        // with exactly this event, so a real account's timeline starts the same way a
        // mocked one did.
        await _timeline.AddAsync(
            TrustEvent.Record(
                userId,
                TrustEventTypes.Joined,
                "Joined Diaspora",
                now,
                "Your trust profile was created.",
                TrustEventTypes.IconFor(TrustEventTypes.Joined)),
            cancellationToken);

        return profile;
    }

    /// <summary>The member's reputation profile, created if absent.</summary>
    public async Task<ReputationProfile> GetOrCreateReputationAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userId);

        var existing = await _reputations.GetByUserAsync(userId, cancellationToken);
        if (existing is not null)
        {
            return existing;
        }

        var reputation = ReputationProfile.Open(userId, _clock.UtcNow);

        // Answered and never stored. See the class summary.
        if (await _erased.IsErasedAsync(userId.Value, cancellationToken))
        {
            return reputation;
        }

        await _reputations.AddAsync(reputation, cancellationToken);

        return reputation;
    }

    /// <summary>Both profiles in one call — the common case for a command that mutates trust.</summary>
    public async Task<(TrustProfile Trust, ReputationProfile Reputation)> GetOrCreateBothAsync(
        UserId userId, CancellationToken cancellationToken = default)
    {
        var trust = await GetOrCreateAsync(userId, cancellationToken);
        var reputation = await GetOrCreateReputationAsync(userId, cancellationToken);

        return (trust, reputation);
    }
}
