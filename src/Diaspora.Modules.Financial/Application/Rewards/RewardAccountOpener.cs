using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Rewards;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Rewards;

/// <summary>
/// Opens a points account for a member who has none. The one door to a new one (22 Dec 2026, PR 6).
/// <para>
/// <b>Never for a member who has been erased.</b> Their points went with their account, and an account is opened
/// on demand from five places: a grant another module published, a hold a signal asked for, and three things
/// staff can do. Each could reach somebody who has gone, and what it opened would be held about them for good,
/// because nothing erases a member twice.
/// </para>
/// <para>
/// Null says so. A consumer then does nothing, and a request says why. Staged and not saved: the caller owns the
/// unit of work.
/// </para>
/// </summary>
public sealed class RewardAccountOpener
{
    /// <summary>What staff are told when the member they named has gone.</summary>
    public const string ErasedMessage = "That member's account was deleted, so they have no points to change.";

    private readonly IRewardAccountRepository _accounts;
    private readonly IErasedMemberCheck _erased;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public RewardAccountOpener(
        IRewardAccountRepository accounts, IErasedMemberCheck erased, IGuidGenerator guids, IClock clock)
    {
        _accounts = accounts;
        _erased = erased;
        _guids = guids;
        _clock = clock;
    }

    public async Task<RewardAccount?> OpenAsync(Guid memberUserId, CancellationToken cancellationToken = default)
    {
        if (await _erased.IsErasedAsync(memberUserId, cancellationToken))
        {
            return null;
        }

        var account = RewardAccount.Open(
            RewardAccountId.From(_guids.NewSequentialGuid()), memberUserId, _clock.UtcNow);

        _accounts.Add(account);

        return account;
    }
}
