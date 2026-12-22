using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Infrastructure.Services;

/// <summary>
/// Answers <see cref="IErasedMemberCheck"/> from the identity store (21 Dec 2026).
/// <para>
/// <b>Erased means what the account says</b>, rather than "soft-deleted" or "no longer found": it is
/// anonymised (<see cref="User.IsAnonymized"/>), or its deletion is <em>due</em>
/// (<see cref="User.IsDeletionDue"/>). An identifier that never named anybody is not an erased member.
/// </para>
/// <para>
/// <b>Due counts, because an erasure in progress looks like nothing else from outside (22 Dec 2026).</b>
/// The account is anonymised in the very last save. Every module before that commits its own, and the
/// events in it are delivered within seconds, from other scopes, while later modules are still erasing:
/// the first version answered "a member like any other" to every one of them, and the notification, the
/// signal or the reputation written then outlived the erasure for good. The due date is what every scope
/// can see. Only due accounts are ever erased, and the save that anonymises one clears the date in the
/// same breath, so there is no moment in between.
/// </para>
/// <para>
/// <b>The line is the date, not the request.</b> A member still waiting — the date ahead of them — can
/// sign in and take the deletion back, and is a member: what happens to them is recorded. Once the date
/// has passed they are gone as far as anything new is concerned, which the sweep, an hourly one, makes
/// true. One who signs in before it reaches them is a member again from the next scope on.
/// </para>
/// <para>
/// <b>Remembered for the scope.</b> A consumer settling a batch, a dispatch with several rules, a store
/// recording a page of signals — each asks about the same member more than once, and the answer has to be
/// the same for all of them. What can change inside a scope is the erasure itself beginning in it. So the
/// scope's <see cref="IErasureContext"/> is asked first, every time, and a member whose erasure began here
/// is erased whatever was remembered before it began.
/// </para>
/// </summary>
public sealed class ErasedMemberCheck : IErasedMemberCheck
{
    private readonly IErasedAccounts _accounts;
    private readonly IErasureContext _erasure;
    private readonly IClock _clock;
    private readonly Dictionary<Guid, bool> _answers = [];

    public ErasedMemberCheck(IErasedAccounts accounts, IErasureContext erasure, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(clock);

        _accounts = accounts;
        _erasure = erasure;
        _clock = clock;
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
        var now = _clock.UtcNow;
        var erased = accounts.Any(account => account.IsAnonymized || account.IsDeletionDue(now));

        _answers[userId] = erased;

        return erased;
    }
}
