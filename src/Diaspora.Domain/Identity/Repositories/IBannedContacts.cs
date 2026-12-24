using Diaspora.Domain.Identity.Erasure;

namespace Diaspora.Domain.Identity.Repositories;

/// <summary>
/// The addresses and numbers nobody may open an account with for now, by fingerprint (23 Dec 2026).
/// <para>
/// There is no list and no search by account, because there is nothing to search by: a <see cref="BannedContact"/> holds
/// a code and a day. One is written where the account behind it is erased, and nowhere else.
/// </para>
/// </summary>
public interface IBannedContacts
{
    /// <summary>
    /// Whether this fingerprint still holds on <paramref name="today"/>. One whose day has come counts for nothing,
    /// whether or not it has been deleted yet.
    /// </summary>
    Task<bool> HoldsAsync(string fingerprint, DateOnly today, CancellationToken cancellationToken = default);

    /// <summary>Deletes every fingerprint whose day has come, at once, and says how many there were.</summary>
    Task<int> DeleteEndedAsync(DateOnly today, CancellationToken cancellationToken = default);
}
