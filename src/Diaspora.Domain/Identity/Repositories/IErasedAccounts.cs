using Diaspora.Domain.Identity.Users;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>
/// Members by identifier with the erased ones included (21 Dec 2026): the question the kernel's member
/// port and its erased-member check ask the identity store.
/// <para>
/// <b>Why a second read.</b> An erased account is anonymised and soft-deleted, so every query through
/// <see cref="IUserRepository"/> — whose filter hides soft-deleted rows — finds nobody, and an erased
/// member could only ever be reported as absent: no "Deleted member" beside what they wrote, and no way
/// to tell a member who was erased from an identifier that never named anybody. This read leaves the
/// filter off; <see cref="User.IsAnonymized"/> is how a caller tells the two apart.
/// </para>
/// <para>
/// A role of its own rather than a thirteenth member on <see cref="IUserRepository"/>, which is at the
/// platform's ceiling for one repository. The user repository answers both, as it does
/// <see cref="IDueAccountDeletions"/>.
/// </para>
/// </summary>
public interface IErasedAccounts
{
    /// <summary>
    /// The accounts among these identifiers, erased ones included, read without tracking. An identifier
    /// with no account at all is simply absent.
    /// </summary>
    Task<IReadOnlyList<User>> GetByIdsIncludingErasedAsync(
        IReadOnlyCollection<UserId> userIds, CancellationToken cancellationToken = default);
}
