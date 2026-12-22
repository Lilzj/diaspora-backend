using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.Notifications.Domain.Digests;

/// <summary>The digest aggregate's persistence port.</summary>
public interface INotificationDigestRepository
{
    Task<NotificationDigest?> GetAsync(
        NotificationDigestId id, CancellationToken cancellationToken = default);

    Task<CursorPagedResult<NotificationDigest>> ListForUserAsync(
        UserId userId, string? cursor, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a daily or weekly digest has been made for this member since then. One they asked for
    /// themselves does not count.
    /// </summary>
    Task<bool> ExistsSinceAsync(
        UserId userId, DateTimeOffset since, CancellationToken cancellationToken = default);

    Task AddAsync(NotificationDigest digest, CancellationToken cancellationToken = default);

    void Update(NotificationDigest digest);
}
