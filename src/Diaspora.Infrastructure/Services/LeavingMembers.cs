using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Infrastructure.Services;

/// <summary>
/// Answers <see cref="ILeavingMembers"/> from the identity store (23 Dec 2026).
/// <para>
/// <b>Read once, and remembered for the scope.</b> One page asks from several places: a list, its total, and
/// every module behind a home feed. They have to agree with each other. Not longer than that, because somebody
/// who signs in is a member again on the very next request, and a copy kept by the process would have to be
/// told so on every machine. The read is an index over the few accounts that have a date.
/// </para>
/// </summary>
public sealed class LeavingMembers : ILeavingMembers
{
    private readonly ILeavingAccounts _accounts;

    private IReadOnlyList<UserId>? _leaving;

    public LeavingMembers(ILeavingAccounts accounts)
    {
        ArgumentNullException.ThrowIfNull(accounts);

        _accounts = accounts;
    }

    public async Task<IReadOnlyList<UserId>> ListAsync(CancellationToken cancellationToken = default) =>
        _leaving ??= await _accounts.ListLeavingAsync(cancellationToken);

    public async Task<bool> IncludesAsync(UserId userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userId);

        return (await ListAsync(cancellationToken)).Contains(userId);
    }
}
