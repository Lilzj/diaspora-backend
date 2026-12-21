using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>
/// Which members' own deletion has come due (21 Dec 2026): the one question the erasure sweep asks the
/// identity store before it loads each of them through <see cref="IUserRepository"/>.
/// <para>
/// A role of its own rather than a thirteenth member on <see cref="IUserRepository"/>, which is at the
/// platform's ceiling for one repository. The user repository answers both.
/// </para>
/// </summary>
public interface IDueAccountDeletions
{
    /// <summary>
    /// Members whose deletion has come due, longest overdue first. Identifiers only: the sweep loads
    /// each member again in a scope of its own, so one member's failure cannot leave changes for the
    /// next one to save.
    /// </summary>
    Task<IReadOnlyList<UserId>> ListDueDeletionsAsync(
        DateTimeOffset now, int limit, CancellationToken cancellationToken = default);
}
