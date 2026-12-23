using Diaspora.Domain.Identity.Agreements;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>
/// Persistence contract for what members agreed to. No update or delete member exists, by design: a record is
/// added once and read.
/// </summary>
public interface IMemberAgreementRepository
{
    Task AddAsync(MemberAgreement agreement, CancellationToken cancellationToken = default);

    /// <summary>Everything one member agreed to, the latest first.</summary>
    Task<IReadOnlyList<MemberAgreement>> ListByUserAsync(UserId userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of a record that was never stored, because the same one arrived a moment earlier. Removes nothing.
    /// </summary>
    void Forget(MemberAgreement agreement);
}
