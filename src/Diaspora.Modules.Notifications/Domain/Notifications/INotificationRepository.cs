using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.Notifications.Domain.Notifications;

/// <summary>
/// The notification aggregate's persistence port, and the two batches the delivery sweep mutates:
/// those due to send and those that have expired.
/// <para>
/// Declared in the domain and implemented in <c>Persistence</c>, so the aggregate's collaborators
/// are expressed in the domain's own language and no handler ever holds a <c>DbContext</c>. That
/// holds for all three roles here, and for <see cref="IHeldNotifications"/>.
/// </para>
/// <para>
/// Those two return tracked aggregates whose caller moves them through their delivery states, so
/// they belong with the writes rather than on a role that reports.
/// </para>
/// </summary>
public interface INotificationRepository
{
    Task<Notification?> GetAsync(NotificationId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a soft-deleted message.
    /// <para>
    /// Separate from <see cref="GetAsync"/> because the global query filter hides exactly the row an
    /// undelete needs — the trap B1.0.1 recorded and every module since has re-learned.
    /// </para>
    /// </summary>
    Task<Notification?> GetIncludingDeletedAsync(
        NotificationId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this very message was already made, by an earlier delivery of the same fact. One its
    /// reader has deleted counts: a repeat must not bring it back.
    /// </summary>
    Task<bool> ExistsIncludingDeletedAsync(
        NotificationId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether this member already has a recent message from the same template about the same subject,
    /// or one that waits for its moment, when <paramref name="onlyWaiting"/> asks for those alone.
    /// Only messages created without a group key of their own can be found by it: the key is stored in
    /// the subject's place.
    /// </summary>
    Task<bool> ExistsRecentlyAsync(
        UserId recipientUserId,
        string templateKey,
        string deduplicationKey,
        DateTimeOffset since,
        bool onlyWaiting,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deliveries the dispatcher should act on now, across every member. One that waits for the daily or
    /// weekly push is not among them.
    /// </summary>
    Task<IReadOnlyList<Notification>> ListDueForDeliveryAsync(
        DateTimeOffset asOf, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// A member's messages about one subject that had not reached them by <paramref name="asOf"/>: the reminders a
    /// scheduled rule left waiting, under the key they were created with (22 Dec 2026).
    /// </summary>
    Task<IReadOnlyList<Notification>> ListScheduledAsync(
        UserId recipientUserId,
        string deduplicationKey,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);

    /// <summary>Messages the retention sweep should age out.</summary>
    Task<IReadOnlyList<Notification>> ListExpiredAsync(
        DateTimeOffset asOf, int limit, CancellationToken cancellationToken = default);

    Task AddAsync(Notification notification, CancellationToken cancellationToken = default);

    void Update(Notification notification);
}

/// <summary>
/// What the channel fan-out asks: the digest batch, notifications in a channel state, and the
/// reconciliation count that catches a channel drifting from the record.
/// </summary>
public interface INotificationChannels
{
    /// <summary>Everything put aside for a digest in a window, newest first, already limited.</summary>
    Task<IReadOnlyList<Notification>> ListForDigestAsync(
        UserId recipientUserId,
        DateTimeOffset windowStart,
        DateTimeOffset windowEnd,
        string? categoryKey,
        int limit,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Notification>> ListByChannelStatusAsync(
        UserId recipientUserId,
        NotificationChannelKind channel,
        DeliveryStatus status,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>The measured counts the reconciliation sweep compares the counters against.</summary>
    Task<InboxCountSnapshot> CountForReconciliationAsync(
        UserId recipientUserId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The member's own inbox: the page, the unread list, and the two counts a badge shows.
/// </summary>
public interface INotificationInbox
{
    Task<CursorPagedResult<Notification>> SearchAsync(
        NotificationQueryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>Everything still unread, for "mark all as read". Loaded in batches by the caller.</summary>
    Task<IReadOnlyList<Notification>> ListUnreadAsync(
        UserId recipientUserId, int limit, CancellationToken cancellationToken = default);

    Task<int> CountUnreadAsync(UserId recipientUserId, CancellationToken cancellationToken = default);

    Task<int> CountPinnedAsync(UserId recipientUserId, CancellationToken cancellationToken = default);
}
