using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Devices;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Notifications.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class NotificationsPrivacy
{
    public const string Module = NotificationsModuleMetadata.Name;

    public const string NotificationsDataSet = "notifications";
    public const string DigestsDataSet = "notification digests";
    public const string DevicesDataSet = "devices registered for notifications";
    public const string PreferencesDataSet = "notification settings";
    public const string InboxDataSet = "inbox counters";
}

/// <summary>
/// Erases every message a member was sent, and everything about how they were reached — 21 Dec 2026.
/// <para>
/// <b>Purged, never removed.</b> Notifications, digests and device registrations are soft-deletable, so
/// a <c>Remove()</c> would only hide them — with every word, the delivery trail and the push token
/// intact. Worse, removing a notification raises <c>NotificationDeletedDomainEvent</c>, whose handler
/// settles the inbox counters by finding the inbox <em>or making one</em>: the inbox this erasure deletes
/// would be counted back into existence by its own deletions. <see cref="IErasurePurge"/> deletes the
/// rows for real, with their deliveries, attempts, actions and entries, and raises nothing.
/// </para>
/// <para>
/// <b>Rows the member already deleted go too</b> (owner's decision N2): read with the filter ignored,
/// because a notification the member deleted still holds its text. Preferences and the inbox are not
/// soft-deletable, so a tracked remove deletes them and the rows they own.
/// </para>
/// <para>
/// <b>Left alone</b> (owner's decision N1): other members' notifications whose words name this member —
/// "Amara replied to your comment". The words were frozen when they were sent, and they are the other
/// member's message, in the other member's inbox. The daily delivery statistics name nobody and are not
/// reported.
/// </para>
/// <para>
/// No push provider is told: the platform subscribes tokens to no topic, so deleting the registration
/// is the whole of forgetting a device.
/// </para>
/// </summary>
public sealed class NotificationsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;

    public NotificationsDataErasureProvider(DiasporaDbContext dbContext, IErasurePurge purge)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);

        _dbContext = dbContext;
        _purge = purge;
    }

    public string Module => NotificationsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var notifications = await _dbContext.Set<Notification>().IgnoreQueryFilters()
            .CountAsync(row => row.RecipientUserId == member, cancellationToken);

        var digests = await _dbContext.Set<NotificationDigest>().IgnoreQueryFilters()
            .CountAsync(row => row.RecipientUserId == member, cancellationToken);

        var devices = await _dbContext.Set<DeviceRegistration>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var preferences = await _dbContext.Set<NotificationPreference>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        var inboxes = await _dbContext.Set<UserInbox>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == member, cancellationToken);

        return Results(notifications, digests, devices, preferences, inboxes);
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        // Everything read first, deleted rows included; each aggregate arrives with the rows it owns.
        var notifications = await _dbContext.Set<Notification>().IgnoreQueryFilters()
            .Where(row => row.RecipientUserId == member)
            .ToListAsync(cancellationToken);

        var digests = await _dbContext.Set<NotificationDigest>().IgnoreQueryFilters()
            .Where(row => row.RecipientUserId == member)
            .ToListAsync(cancellationToken);

        var devices = await _dbContext.Set<DeviceRegistration>().IgnoreQueryFilters()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        var preferences = await _dbContext.Set<NotificationPreference>().IgnoreQueryFilters()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        var inboxes = await _dbContext.Set<UserInbox>().IgnoreQueryFilters()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        if (notifications.Count + digests.Count + devices.Count + preferences.Count + inboxes.Count > 0)
        {
            // One save. Nothing staged here raises an event, so there is nothing that must go out while
            // a row still exists — and nothing that could count the inbox back.
            await _dbContext.SaveStagedAsync(
                () =>
                {
                    _purge.PurgeRange(notifications);
                    _purge.PurgeRange(digests);
                    _purge.PurgeRange(devices);
                    _dbContext.Set<NotificationPreference>().RemoveRange(preferences);
                    _dbContext.Set<UserInbox>().RemoveRange(inboxes);

                    return Task.CompletedTask;
                },
                cancellationToken);
        }

        return Results(notifications.Count, digests.Count, devices.Count, preferences.Count, inboxes.Count);
    }

    private static ErasureResult[] Results(
        int notifications, int digests, int devices, int preferences, int inboxes) =>
    [
        Deleted(NotificationsPrivacy.NotificationsDataSet, notifications),
        Deleted(NotificationsPrivacy.DigestsDataSet, digests),
        Deleted(NotificationsPrivacy.DevicesDataSet, devices),
        Deleted(NotificationsPrivacy.PreferencesDataSet, preferences),
        Deleted(NotificationsPrivacy.InboxDataSet, inboxes),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(NotificationsPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);
}

/// <summary>
/// Gives a member back what they were sent and how they asked to be reached — 21 Dec 2026.
/// <para>
/// <b>Notifications</b> as the member saw them: the words, what they did with each, where it led and
/// which module sent it, with each channel's delivery state. A reminder they have not had yet says when it
/// comes, and has not been sent. <b>Not</b> the ones they deleted (owner's
/// decision N2): a member who deleted a message asked for it to be gone, and handing it back in their
/// own download would be the opposite. <b>Digests</b> with their lines; <b>devices</b> without the push
/// token or the device identifier — a token is a credential for somebody else's service, and the
/// identifier is the client's own bookkeeping; <b>settings</b> as the member set them. The inbox
/// counters are the platform's arithmetic over the messages, not something the member contributed, and
/// are not in the file.
/// </para>
/// </summary>
public sealed class NotificationsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public NotificationsDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => NotificationsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        // The filter is ignored and the deleted rows excluded by name, so N2 reads as a decision
        // rather than as a side effect of a global filter.
        var notifications = await _dbContext.Set<Notification>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.RecipientUserId == member && !row.IsDeleted)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var digests = await _dbContext.Set<NotificationDigest>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.RecipientUserId == member)
            .OrderBy(row => row.GeneratedAt)
            .ToListAsync(cancellationToken);

        var devices = await _dbContext.Set<DeviceRegistration>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.RegisteredAt)
            .ToListAsync(cancellationToken);

        var preferences = await _dbContext.Set<NotificationPreference>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        return
        [
            Section(NotificationsPrivacy.NotificationsDataSet, notifications.Select(NotificationRecord)),
            Section(NotificationsPrivacy.DigestsDataSet, digests.Select(DigestRecord)),
            Section(NotificationsPrivacy.DevicesDataSet, devices.Select(DeviceRecord)),
            Section(NotificationsPrivacy.PreferencesDataSet, preferences.Select(PreferenceRecord)),
        ];
    }

    private static Dictionary<string, object?> NotificationRecord(Notification notification) =>
        new(StringComparer.Ordinal)
        {
            ["category"] = notification.CategoryKey,
            ["title"] = notification.Content.Title,
            ["body"] = notification.Content.Body,
            ["status"] = notification.Status.ToString(),
            ["plannedFor"] = notification.IsScheduled
                ? notification.DeliveryFor(NotificationChannelKind.InApp)?.DeliverAfter
                : null,
            ["sentAt"] = notification.IsScheduled ? null : notification.CreatedAt,
            ["openedAt"] = notification.Engagement.OpenedAt,
            ["clickedAt"] = notification.Engagement.ClickedAt,
            ["archivedAt"] = notification.Engagement.ArchivedAt,
            ["isPinned"] = notification.IsPinned,
            ["isStarred"] = notification.IsStarred,
            ["link"] = notification.PrimaryLink?.Route,
            ["sourceModule"] = notification.Source.Module,
            ["deliveries"] = notification.Deliveries
                .Select(delivery => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["channel"] = delivery.Channel.ToString(),
                    ["status"] = delivery.Status.ToString(),
                })
                .ToList(),
        };

    private static Dictionary<string, object?> DigestRecord(NotificationDigest digest) =>
        new(StringComparer.Ordinal)
        {
            ["frequency"] = digest.Frequency.ToString(),
            ["status"] = digest.Status.ToString(),
            ["category"] = digest.CategoryKey,
            ["countryCode"] = digest.CountryCode,
            ["windowStart"] = digest.WindowStart,
            ["windowEnd"] = digest.WindowEnd,
            ["generatedAt"] = digest.GeneratedAt,
            ["sentAt"] = digest.SentAt,
            ["openedAt"] = digest.OpenedAt,
            ["totalCount"] = digest.TotalCount,
            ["entries"] = digest.Entries
                .Select(entry => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["category"] = entry.CategoryKey,
                    ["title"] = entry.Title,
                    ["summary"] = entry.Summary,
                    ["link"] = entry.Route,
                    ["occurredAt"] = entry.OccurredAt,
                })
                .ToList(),
        };

    private static Dictionary<string, object?> DeviceRecord(DeviceRegistration device) =>
        new(StringComparer.Ordinal)
        {
            ["platform"] = device.Platform.ToString(),
            ["channel"] = device.Channel.ToString(),
            ["friendlyName"] = device.FriendlyName,
            ["appVersion"] = device.AppVersion,
            ["registeredAt"] = device.RegisteredAt,
            ["lastActiveAt"] = device.LastActiveAt,
            ["lastDeliveredAt"] = device.LastDeliveredAt,
            ["isActive"] = device.IsDeliverable,
            ["suppressionReason"] = device.SuppressionReason,
        };

    private static Dictionary<string, object?> PreferenceRecord(NotificationPreference preference) =>
        new(StringComparer.Ordinal)
        {
            ["language"] = preference.Language,
            ["timeZone"] = preference.TimeZoneId,
            ["quietHours"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["enabled"] = preference.QuietHours.IsEnabled,
                ["startHour"] = preference.QuietHours.StartHour,
                ["endHour"] = preference.QuietHours.EndHour,
            },
            ["digest"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["frequency"] = preference.Digest.Frequency.ToString(),
                ["hourOfDay"] = preference.Digest.HourOfDay,
                ["dayOfWeek"] = preference.Digest.DayOfWeek.ToString(),
            },
            ["doNotDisturb"] = preference.DoNotDisturb,
            ["allowsMarketing"] = preference.AllowsMarketing,
            ["marketingChosenAt"] = preference.MarketingChosenAt,
            ["marketingChosenIn"] = preference.MarketingChosenIn,
            ["channels"] = preference.Channels
                .Select(channel => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["channel"] = channel.Channel.ToString(),
                    ["enabled"] = channel.IsEnabled,
                })
                .ToList(),
            ["categories"] = preference.Categories
                .Select(category => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["category"] = category.CategoryKey,
                    ["inApp"] = category.InApp,
                    ["push"] = category.Push,
                    ["email"] = category.Allows(NotificationChannelKind.Email),
                    ["useDigest"] = category.UseDigest,
                    ["muted"] = category.IsMuted,
                    ["unsubscribedAt"] = category.UnsubscribedAt,
                    ["unsubscribedFrom"] = category.UnsubscribeSource,
                })
                .ToList(),
            ["updatedAt"] = preference.ModifiedAt ?? preference.CreatedAt,
        };

    private static ExportSection Section(
        string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(NotificationsPrivacy.Module, dataSet, [.. records]);
}
