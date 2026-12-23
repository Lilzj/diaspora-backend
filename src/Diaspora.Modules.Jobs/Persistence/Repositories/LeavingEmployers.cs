using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Jobs.Persistence.Repositories;

/// <summary>
/// Which employers are out of public sight because the people behind them are waiting for their accounts to be
/// deleted (23 Dec 2026). Written once, for the board, the employer's page and everything by its link.
/// </summary>
internal static class LeavingEmployers
{
    /// <summary>
    /// Those with nobody else on the team. One that somebody else still helps run stays where it is, and keeps
    /// its jobs: an erasure leaves it to them.
    /// </summary>
    public static IQueryable<EmployerProfile> RunOnlyBy(
        this IQueryable<EmployerProfile> employers, IReadOnlyList<UserId> leaving) =>
        employers.Where(employer =>
            employer.Members.Any(member => leaving.Contains(member.UserId))
            && !employer.Members.Any(member => !leaving.Contains(member.UserId)));
}
