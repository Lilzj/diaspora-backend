using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Infrastructure.Services;

/// <summary>
/// Answers <see cref="IErasedMemberCheck"/> from the identity store (21 Dec 2026).
/// <para>
/// <b>Erased means what <c>User.IsAnonymized</c> says</b>, the account's own record of it, rather than
/// "soft-deleted" or "no longer found": a member waiting to be deleted is neither, and an identifier that
/// never named anybody is not an erased member either.
/// </para>
/// <para>
/// <b>Remembered for the scope.</b> A consumer settling a batch, a dispatch with several rules, a store
/// recording a page of signals — each asks about the same member more than once, and the answer cannot
/// change back: nothing un-erases an account. What can change inside a scope is the other direction, and
/// only one way: the erasure itself. So the scope's <see cref="IErasureContext"/> is asked first, every
/// time, and a member whose erasure began here is erased whatever was remembered before it began.
/// </para>
/// </summary>
public sealed class ErasedMemberCheck : IErasedMemberCheck
{
    private readonly IErasedAccounts _accounts;
    private readonly IErasureContext _erasure;
    private readonly Dictionary<Guid, bool> _answers = [];

    public ErasedMemberCheck(IErasedAccounts accounts, IErasureContext erasure)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(erasure);

        _accounts = accounts;
        _erasure = erasure;
    }

    public async Task<bool> IsErasedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty)
        {
            return false;
        }

        if (_erasure.IsErasing(userId))
        {
            return true;
        }

        if (_answers.TryGetValue(userId, out var known))
        {
            return known;
        }

        var accounts = await _accounts.GetByIdsIncludingErasedAsync([UserId.From(userId)], cancellationToken);
        var erased = accounts.Any(account => account.IsAnonymized);

        _answers[userId] = erased;

        return erased;
    }
}
