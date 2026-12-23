using Diaspora.Contracts.Identity.V1;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Application.Identity.Access;

/// <summary>
/// Answers <see cref="IMemberOnboarding"/> from where the account stands now.
/// <para>
/// Remembered for the scope, because one home feed asks once for each of its rows.
/// </para>
/// </summary>
public sealed class MemberOnboarding : IMemberOnboarding
{
    private readonly IUserRepository _users;
    private readonly Dictionary<Guid, bool> _answers = [];

    public MemberOnboarding(IUserRepository users)
    {
        ArgumentNullException.ThrowIfNull(users);

        _users = users;
    }

    public async Task<bool> HasCompletedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        if (_answers.TryGetValue(userId, out var known))
        {
            return known;
        }

        // Not GetByIdAsync, which would bring the account into the save of whoever asks.
        var accounts = await _users.GetByIdsAsync([UserId.From(userId)], cancellationToken);

        return _answers[userId] = accounts.Any(account =>
            BeforeAnyRestriction(account.AccessState, account.PreviousAccessState).IsOnboarded);
    }

    /// <summary>
    /// A restricted account that does not say what it was before is at limited access, as when it is reinstated.
    /// </summary>
    private static AccessState BeforeAnyRestriction(AccessState now, AccessState? before) =>
        now.IsRestricted ? before ?? AccessState.LimitedAccess : now;
}
