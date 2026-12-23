using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>
/// Everybody whose own deletion is scheduled (23 Dec 2026): the question the kernel's leaving-members port
/// asks the identity store.
/// <para>
/// A role of its own for the reason <see cref="IDueAccountDeletions"/> is one: <see cref="IUserRepository"/>
/// is at the platform's ceiling for one repository. The user repository answers this too.
/// </para>
/// </summary>
public interface ILeavingAccounts
{
    /// <summary>
    /// The accounts with a deletion date, ahead of them or behind. All of them, unlike the sweep's question:
    /// one left out here would be one still in public.
    /// </summary>
    Task<IReadOnlyList<UserId>> ListLeavingAsync(CancellationToken cancellationToken = default);
}
