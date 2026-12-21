using System.Globalization;
using Diaspora.Modules.Integrations.Application.Services;
using Diaspora.Modules.Integrations.Domain.Calendar;
using Diaspora.Modules.Integrations.Domain.Connections;
using Diaspora.Modules.Integrations.Domain.Enums;
using Diaspora.Modules.Integrations.Domain.Identifiers;
using Diaspora.Modules.Integrations.Domain.OAuth;
using Diaspora.Modules.Integrations.Domain.Providers;
using Diaspora.Modules.Integrations.Domain.Sync;
using Diaspora.Modules.Integrations.Domain.Webhooks;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Integrations.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class IntegrationsPrivacy
{
    public const string Module = IntegrationsModuleMetadata.Name;

    public const string ConnectionsDataSet = "connected accounts";
    public const string AuthorizationsDataSet = "account connections being set up";
    public const string CalendarLinksDataSet = "calendar entries added for you";
    public const string CalendarSettingsDataSet = "calendar settings";
    public const string SyncRunsDataSet = "calendar sync history";
    public const string WebhooksDataSet = "notices received from connected services";

    /// <summary>
    /// Who ended the connections, as the disconnection contract says it. Not "member" and not
    /// "provider": the notification that tells a member a provider dropped their connection fires
    /// for "provider" alone.
    /// </summary>
    public const string Initiator = "erasure";

    public const string CalendarEntriesReason =
        "Entries added to your own calendar stay there. Remove them in your calendar if you no longer "
        + "want them.";

    /// <summary>
    /// What the member is told when a provider did not confirm that the access it granted was
    /// withdrawn: the grant may still be there, and only the member can remove it.
    /// </summary>
    public static string UnconfirmedReason(IReadOnlyList<string> vendors)
    {
        var named = vendors.Count == 1
            ? vendors[0]
            : $"{string.Join(", ", vendors.Take(vendors.Count - 1))} and {vendors[^1]}";

        return vendors.Count == 1
            ? $"{named} did not confirm the revocation; remove access from your {named} account."
            : $"{named} did not confirm the revocation; remove access from your {named} accounts.";
    }

    /// <summary>
    /// The company behind a provider key, as a member would name it: <c>calendar.google</c> is Google.
    /// Read from the key's second segment, so a key that no longer parses still names somebody.
    /// </summary>
    public static string Vendor(string provider)
    {
        var separator = provider.IndexOf('.', StringComparison.Ordinal);
        var vendor = separator >= 0 && separator < provider.Length - 1 ? provider[(separator + 1)..] : provider;

        return string.Join(
            ' ',
            vendor.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(word)));
    }
}

/// <summary>
/// Erases the member's connections to outside services, and the calendar state they left — 21 Dec 2026.
/// <para>
/// <b>Revoked at the provider first.</b> Every connection goes through
/// <see cref="IntegrationDisconnectService"/>, the same door the disconnect route uses: it asks the
/// provider to drop the grant, drops both encrypted tokens and forgets the calendar state the grant
/// leaves stranded. That is the one outside effect here, and it happens before anything is saved; it is
/// safe to repeat, so a re-run asks again. The initiator is <c>erasure</c>, so the rule that tells a
/// member "the provider disconnected you" stays quiet.
/// </para>
/// <para>
/// <b>Then every row goes:</b> the connections, the authorisations still in progress, the calendar
/// links, the calendar settings, the sync history, and the log of provider callbacks about the
/// member's connections (owner's decision I1). Nothing in this module is soft-deletable, so a tracked
/// remove is a real delete.
/// </para>
/// <para>
/// <b>A provider that did not confirm is named</b> in the result's reason, with what the member can do
/// about it: the grant may still be on their account at the provider, and only they can remove it. The
/// calendar entries the integration created are not touched — they are in the member's own calendar,
/// deleting them would need the grant being revoked, and the receipt says so.
/// </para>
/// </summary>
public sealed class IntegrationsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IntegrationDisconnectService _disconnect;

    public IntegrationsDataErasureProvider(DiasporaDbContext dbContext, IntegrationDisconnectService disconnect)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(disconnect);

        _dbContext = dbContext;
        _disconnect = disconnect;
    }

    public string Module => IntegrationsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var connections = await Connections(userId)
            .AsNoTracking()
            .Select(row => new { row.Id, row.ProviderDomain })
            .ToListAsync(cancellationToken);

        var connectionIds = connections.Select(row => row.Id).ToList();
        var links = await Links(userId, connectionIds).CountAsync(cancellationToken);

        return Results(
            connections: connections.Count,
            authorizations: await Authorizations(userId).CountAsync(cancellationToken),
            links: links,
            settings: await Settings(userId).CountAsync(cancellationToken),
            syncRuns: await SyncRuns(userId, connectionIds).CountAsync(cancellationToken),
            webhooks: await Webhooks(connectionIds).CountAsync(cancellationToken),
            hadCalendar: links > 0 || connections.Any(row => IsCalendar(row.ProviderDomain)),
            unconfirmed: []);
    }

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        // Everything read first, tracked. The disconnect service reads the same rows again and is
        // handed these very instances by the context.
        var connections = await Connections(userId).ToListAsync(cancellationToken);
        var connectionIds = connections.Select(row => row.Id).ToList();

        var authorizations = await Authorizations(userId).ToListAsync(cancellationToken);
        var links = await Links(userId, connectionIds).ToListAsync(cancellationToken);
        var settings = await Settings(userId).ToListAsync(cancellationToken);
        var syncRuns = await SyncRuns(userId, connectionIds).ToListAsync(cancellationToken);
        var webhooks = await Webhooks(connectionIds).ToListAsync(cancellationToken);

        var hadCalendar = links.Count > 0 || connections.Any(row => IsCalendar(row.ProviderDomain));
        var unconfirmed = new List<string>();

        if (connections.Count + authorizations.Count + links.Count + settings.Count + syncRuns.Count
            + webhooks.Count > 0)
        {
            var caller = new IntegrationCaller(IntegrationOwnerKind.User, userId);

            await _dbContext.SaveStagedAsync(
                async () =>
                {
                    foreach (var connection in connections)
                    {
                        // The revocation, at the provider, before the save. A key that no longer
                        // parses names a provider this platform no longer speaks to, so there is
                        // nobody to ask; the row still goes, and the reason says so.
                        if (ProviderKey.TryParse(connection.Provider, out var key))
                        {
                            await _disconnect.DisconnectAsync(
                                caller, key, revokeAtProvider: true, IntegrationsPrivacy.Initiator,
                                cancellationToken);
                        }

                        // Granted at some point, and no provider has ever confirmed taking it back —
                        // now or when the member disconnected it earlier.
                        if (connection.ConnectedAt is not null && !connection.RevokedAtProvider)
                        {
                            unconfirmed.Add(IntegrationsPrivacy.Vendor(connection.Provider));
                        }
                    }

                    _dbContext.Set<ProcessedIntegrationWebhook>().RemoveRange(webhooks);
                    _dbContext.Set<IntegrationSyncRun>().RemoveRange(syncRuns);
                    _dbContext.Set<CalendarEventLink>().RemoveRange(links);
                    _dbContext.Set<IntegrationCalendarSettings>().RemoveRange(settings);
                    _dbContext.Set<OAuthAuthorizationRequest>().RemoveRange(authorizations);
                    _dbContext.Set<IntegrationConnection>().RemoveRange(connections);
                },
                cancellationToken);
        }

        return Results(
            connections.Count,
            authorizations.Count,
            links.Count,
            settings.Count,
            syncRuns.Count,
            webhooks.Count,
            hadCalendar,
            [.. unconfirmed.Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The member's own connections. Only a member's own kind exists today.</summary>
    private IQueryable<IntegrationConnection> Connections(Guid userId) =>
        _dbContext.Set<IntegrationConnection>().IgnoreQueryFilters()
            .Where(row => row.OwnerKind == IntegrationOwnerKind.User && row.OwnerId == userId);

    private IQueryable<OAuthAuthorizationRequest> Authorizations(Guid userId) =>
        _dbContext.Set<OAuthAuthorizationRequest>().IgnoreQueryFilters()
            .Where(row => row.OwnerKind == IntegrationOwnerKind.User && row.OwnerId == userId);

    /// <summary>By owner, and by connection for a link whose owner was never written.</summary>
    private IQueryable<CalendarEventLink> Links(Guid userId, List<IntegrationConnectionId> connectionIds) =>
        _dbContext.Set<CalendarEventLink>().IgnoreQueryFilters()
            .Where(row => row.OwnerId == userId || connectionIds.Contains(row.ConnectionId));

    private IQueryable<IntegrationCalendarSettings> Settings(Guid userId) =>
        _dbContext.Set<IntegrationCalendarSettings>().IgnoreQueryFilters()
            .Where(row => row.OwnerId == userId);

    private IQueryable<IntegrationSyncRun> SyncRuns(Guid userId, List<IntegrationConnectionId> connectionIds) =>
        _dbContext.Set<IntegrationSyncRun>().IgnoreQueryFilters()
            .Where(row => row.OwnerId == userId || connectionIds.Contains(row.ConnectionId));

    /// <summary>The provider callbacks recorded against the member's connections (I1).</summary>
    private IQueryable<ProcessedIntegrationWebhook> Webhooks(List<IntegrationConnectionId> connectionIds) =>
        _dbContext.Set<ProcessedIntegrationWebhook>().IgnoreQueryFilters()
            .Where(row => row.ConnectionId != null && connectionIds.Contains(row.ConnectionId!));

    private static bool IsCalendar(string domain) =>
        string.Equals(domain, ProviderKey.Domains.Calendar, StringComparison.Ordinal);

    private static ErasureResult[] Results(
        int connections,
        int authorizations,
        int links,
        int settings,
        int syncRuns,
        int webhooks,
        bool hadCalendar,
        IReadOnlyList<string> unconfirmed) =>
    [
        Result(IntegrationsPrivacy.ConnectionsDataSet, connections,
            unconfirmed.Count > 0 ? IntegrationsPrivacy.UnconfirmedReason(unconfirmed) : null),
        Result(IntegrationsPrivacy.AuthorizationsDataSet, authorizations),
        Result(IntegrationsPrivacy.CalendarLinksDataSet, links,
            hadCalendar ? IntegrationsPrivacy.CalendarEntriesReason : null),
        Result(IntegrationsPrivacy.CalendarSettingsDataSet, settings),
        Result(IntegrationsPrivacy.SyncRunsDataSet, syncRuns),
        Result(IntegrationsPrivacy.WebhooksDataSet, webhooks),
    ];

    private static ErasureResult Result(string dataSet, int count, string? reason = null) =>
        new(IntegrationsPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count, reason);
}

/// <summary>
/// Gives a member back their connections to outside services and their calendar settings — 21 Dec 2026.
/// <para>
/// Each connection as the member's settings screen shows it — the provider, its state, the account
/// label, the scopes granted, the dates and the last failure — and the calendar settings, the entries
/// written to their calendar and the sync history. <b>Never</b> the encrypted tokens or the key that
/// sealed them: a token is a live credential for the member's account at somebody else's service, and a
/// download is a file that travels. The authorisations in progress hold only one-time security material
/// and the provider callbacks are the provider's messages; neither is in the file.
/// </para>
/// </summary>
public sealed class IntegrationsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public IntegrationsDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => IntegrationsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var connections = await _dbContext.Set<IntegrationConnection>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.OwnerKind == IntegrationOwnerKind.User && row.OwnerId == userId)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var providers = connections.ToDictionary(row => row.Id, row => row.Provider);
        var connectionIds = connections.Select(row => row.Id).ToList();

        var settings = await _dbContext.Set<IntegrationCalendarSettings>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.OwnerId == userId)
            .ToListAsync(cancellationToken);

        var links = await _dbContext.Set<CalendarEventLink>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.OwnerId == userId || connectionIds.Contains(row.ConnectionId))
            .OrderBy(row => row.WrittenAt)
            .ToListAsync(cancellationToken);

        var syncRuns = await _dbContext.Set<IntegrationSyncRun>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.OwnerId == userId || connectionIds.Contains(row.ConnectionId))
            .OrderBy(row => row.StartedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(IntegrationsPrivacy.ConnectionsDataSet, connections.Select(ConnectionRecord)),
            Section(IntegrationsPrivacy.CalendarSettingsDataSet, settings.Select(SettingsRecord)),
            Section(IntegrationsPrivacy.CalendarLinksDataSet,
                links.Select(link => LinkRecord(link, providers.GetValueOrDefault(link.ConnectionId)))),
            Section(IntegrationsPrivacy.SyncRunsDataSet, syncRuns.Select(SyncRunRecord)),
        ];
    }

    private static Dictionary<string, object?> ConnectionRecord(IntegrationConnection connection) =>
        new(StringComparer.Ordinal)
        {
            ["provider"] = connection.Provider,
            ["status"] = connection.Status.ToString(),
            ["accountLabel"] = connection.AccountLabel,
            ["scopes"] = connection.Scopes.ToList(),
            ["createdAt"] = connection.CreatedAt,
            ["connectedAt"] = connection.ConnectedAt,
            ["lastSuccessAt"] = connection.LastSuccessAt,
            ["revokedAt"] = connection.RevokedAt,
            ["revokedAtProvider"] = connection.RevokedAtProvider,
            ["lastFailure"] = connection.LastFailure is { } failure
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = failure.Kind.ToString(),
                    ["message"] = failure.Message,
                    ["at"] = failure.OccurredAt,
                }
                : null,
        };

    private static Dictionary<string, object?> SettingsRecord(IntegrationCalendarSettings settings) =>
        new(StringComparer.Ordinal)
        {
            ["enabled"] = settings.Enabled,
            ["defaultCalendarId"] = settings.DefaultCalendarId,
            ["defaultProvider"] = settings.DefaultProvider,
            ["autoExportRsvps"] = settings.AutoExportRsvps,
            ["twoWaySyncEnabled"] = settings.TwoWaySyncEnabled,
            ["syncFrequency"] = settings.SyncFrequency,
            ["defaultReminderMinutes"] = settings.DefaultReminderMinutes.ToList(),
            ["timeZoneBehaviour"] = settings.TimeZoneBehaviour,
            ["conflictBehaviour"] = settings.ConflictBehaviour,
            ["updatedAt"] = settings.UpdatedAt,
        };

    private static Dictionary<string, object?> LinkRecord(CalendarEventLink link, string? provider) =>
        new(StringComparer.Ordinal)
        {
            ["provider"] = provider,
            ["calendarId"] = link.CalendarId,
            ["sourceKind"] = link.SourceKind,
            ["sourceId"] = link.SourceId,
            ["externalEventId"] = link.ExternalEventId,
            ["viewUrl"] = link.ViewUrl,
            ["state"] = link.State.ToString(),
            ["writtenAt"] = link.WrittenAt,
            ["removedAt"] = link.RemovedAt,
        };

    private static Dictionary<string, object?> SyncRunRecord(IntegrationSyncRun run) =>
        new(StringComparer.Ordinal)
        {
            ["provider"] = run.Provider,
            ["calendarId"] = run.CalendarId,
            ["direction"] = run.Direction.ToString(),
            ["phase"] = run.Phase.ToString(),
            ["startedAt"] = run.StartedAt,
            ["completedAt"] = run.CompletedAt,
            ["itemsSynced"] = run.ItemsSynced,
            ["itemsFailed"] = run.ItemsFailed,
            ["failureReasons"] = run.FailureReasons.ToList(),
            ["needsAttention"] = run.NeedsAttention,
        };

    private static ExportSection Section(
        string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(IntegrationsPrivacy.Module, dataSet, [.. records]);
}
