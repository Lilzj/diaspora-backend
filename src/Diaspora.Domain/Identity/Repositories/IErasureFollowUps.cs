using Diaspora.Domain.Identity.Erasure;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>Which erased accounts have to be gone through again, and when (23 Dec 2026).</summary>
public interface IErasureFollowUps
{
    /// <summary>
    /// What is due, longest overdue first. Read without tracking: the sweep goes through each account in a scope of its
    /// own, so one account's failure cannot leave changes for the next one to save.
    /// </summary>
    Task<IReadOnlyList<ErasureFollowUp>> ListDueAsync(
        DateTimeOffset now, int limit, CancellationToken cancellationToken = default);

    /// <summary>One account's own, to change or to remove.</summary>
    Task<IReadOnlyList<ErasureFollowUp>> ListForAccountAsync(
        UserId userId, CancellationToken cancellationToken = default);

    void Add(ErasureFollowUp followUp);

    void Remove(ErasureFollowUp followUp);
}
