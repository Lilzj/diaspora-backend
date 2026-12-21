using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Diaspora.Contracts.Integrations.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Integrations.Domain.Calendar;
using Diaspora.Modules.Integrations.Domain.Connections;
using Diaspora.Modules.Integrations.Domain.Enums;
using Diaspora.Modules.Integrations.Domain.Identifiers;
using Diaspora.Modules.Integrations.Domain.OAuth;
using Diaspora.Modules.Integrations.Domain.Sync;
using Diaspora.Modules.Integrations.Domain.Webhooks;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Integrations — 21 Dec 2026, against the deterministic provider.
/// <para>
/// Every connection is revoked at its provider before anything is saved, through the same service the
/// disconnect route uses; then every row about the member goes — the connections, the authorisations in
/// progress, the calendar links and settings, the sync history and the provider callbacks about their
/// connections. A provider that does not confirm the revocation is named in the receipt with what the
/// member can do about it, and the rows go regardless. The download never carries a token.
/// </para>
/// </summary>
public sealed class IntegrationsPrivacyTests : IdentityTestBase<IntegrationsWebApplicationFactory>
{
    private const string Module = "Integrations";
    private const string Root = "/api/v1/integrations";
    private const string Calendar = IntegrationsWebApplicationFactory.CalendarProvider;
    private const string Redirect = "https://app.diaspora.test/oauth/callback";

    /// <summary>A PKCE verifier of legal length (RFC 7636: 43–128 characters).</summary>
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk-integration";

    private const string ConnectionsDataSet = "connected accounts";
    private const string AuthorizationsDataSet = "account connections being set up";
    private const string LinksDataSet = "calendar entries added for you";
    private const string SettingsDataSet = "calendar settings";
    private const string SyncRunsDataSet = "calendar sync history";
    private const string WebhooksDataSet = "notices received from connected services";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IntegrationsPrivacyTests(IntegrationsWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_revokes_every_connection_at_its_provider_and_deletes_every_row()
    {
        var other = await SeedAsync();
        var member = await SeedAsync();

        var before = await HeldAboutAsync(member);
        var otherBefore = await HeldAboutAsync(other);

        before.Connections.Should().Be(1);
        before.Links.Should().Be(1);
        before.Settings.Should().Be(1);
        before.SyncRuns.Should().Be(1);
        before.Webhooks.Should().Be(1);
        before.Authorizations.Should().BeGreaterThanOrEqualTo(1, "an authorisation started and never finished");

        var preview = await Factory.PreviewModuleAsync(Module, member.UserId);

        preview.Outcome(ConnectionsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(AuthorizationsDataSet).Should().Be((ErasureOutcome.Deleted, before.Authorizations));
        preview.Outcome(LinksDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SettingsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SyncRunsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(WebhooksDataSet).Should().Be((ErasureOutcome.Deleted, 1));

        var revocations = Factory.Provider.RevokeCalls;

        var erased = await Factory.EraseModuleAsync(Module, member.UserId);
        preview.ShouldMatchErasure(erased);

        Factory.Provider.RevokeCalls.Should().Be(revocations + 1,
            "the member's one connection was revoked at the provider, and nobody else's");

        erased.Result(ConnectionsDataSet).Reason.Should().BeNull("the provider confirmed the revocation");
        erased.Result(LinksDataSet).Reason.Should().Contain("calendar",
            "the receipt says the entries added to the member's own calendar stay there");

        (await HeldAboutAsync(member)).Should().Be(new Held(0, 0, 0, 0, 0, 0), "all six tables hold nothing");

        // The entry the integration wrote is still in the member's own calendar.
        Factory.Provider.Events.Should().ContainKey(member.ExternalEventId);

        // Another member's connection and everything around it are untouched.
        (await HeldAboutAsync(other)).Should().Be(otherBefore);
        (await ConnectionStatusAsync(other.UserId)).Should().Be(IntegrationConnectionStatus.Connected);

        (await Factory.EraseModuleAsync(Module, member.UserId)).ShouldHoldNothing();

        (await Factory.PreviewAccountErasureAsync(member.UserId)).ModulesWithoutErasureProvider
            .Should().NotContain(Module);
    }

    /// <summary>
    /// A provider that fails the revocation does not keep the rows: they go regardless, and the member is
    /// told the grant may still be on their account, and where to remove it.
    /// </summary>
    [Fact]
    public async Task A_revocation_the_provider_fails_still_deletes_the_rows_and_says_what_to_do()
    {
        var member = await SeedAsync();
        var revocations = Factory.Provider.RevokeCalls;

        Factory.Provider.NextFailure = IntegrationFailureKind.Unavailable;

        IReadOnlyList<ErasureResult> erased;

        try
        {
            erased = await Factory.EraseModuleAsync(Module, member.UserId);
        }
        finally
        {
            Factory.Provider.NextFailure = null;
        }

        Factory.Provider.RevokeCalls.Should().Be(revocations + 1, "the revocation was asked for");

        var connections = erased.Result(ConnectionsDataSet);
        connections.Outcome.Should().Be(ErasureOutcome.Deleted);
        connections.RecordsAffected.Should().Be(1);
        connections.Reason.Should().Be(
            "Google did not confirm the revocation; remove access from your Google account.");

        (await HeldAboutAsync(member)).Should().Be(new Held(0, 0, 0, 0, 0, 0));
    }

    [Fact]
    public async Task Export_gives_back_connections_and_calendar_state_and_never_a_token()
    {
        var member = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, member.UserId);

        var connection = sections.Records(ConnectionsDataSet).Should().ContainSingle().Subject;
        connection.Keys.Should().Contain(new[]
        {
            "provider", "status", "accountLabel", "scopes", "connectedAt", "revokedAt", "lastSuccessAt", "lastFailure"
        });
        connection["provider"].Should().Be(Calendar);
        connection["status"].Should().Be("Connected");
        connection["accountLabel"].Should().Be($"{member.ExternalAccountId}@example.test");

        sections.Records(SettingsDataSet).Should().ContainSingle().Which["defaultCalendarId"].Should().Be("primary");
        sections.Records(LinksDataSet).Should().ContainSingle().Which["externalEventId"].Should().Be(member.ExternalEventId);
        sections.Records(SyncRunsDataSet).Should().ContainSingle().Which["direction"].Should().Be("Export");

        sections.AllKeys().Should().NotContain(key =>
            key.Contains("token", StringComparison.OrdinalIgnoreCase)
            || key.Contains("cipher", StringComparison.OrdinalIgnoreCase)
            || key.Contains("keyId", StringComparison.OrdinalIgnoreCase));

        var ciphers = await CiphersAsync(member.UserId);
        sections.AllValues().Should().NotContain(value => ciphers.Contains(value), "no stored credential leaves");

        (await Factory.ExportAccountAsync(member.UserId)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The erasure announces the disconnection — as the erasure, so the "a provider disconnected you" rule
    /// stays quiet — and delivering it writes nothing about the member: no row here, no notification.
    /// </summary>
    [Fact]
    public async Task The_disconnection_it_announces_writes_nothing_about_the_member()
    {
        var member = await SeedAsync();
        await Factory.DrainOutboxAsync();

        await Factory.EraseModuleAsync(Module, member.UserId);

        var announced = (await Factory.PendingOutboxAsync(
                typeof(IntegrationDisconnectedIntegrationEvent).FullName, limit: 500))
            .Select(message => JsonNode.Parse(message.Payload)!.AsObject())
            .Where(payload => payload["UserId"]?.GetValue<Guid>() == member.UserId)
            .ToList();

        announced.Should().ContainSingle("one connection, one disconnection")
            .Which["Initiator"]!.GetValue<string>().Should().Be("erasure");

        var notifications = await NotificationsAsync(member.UserId);

        await Factory.EraseAccountAsync(member.UserId);
        await Factory.DrainOutboxAsync();

        (await HeldAboutAsync(member)).Should().Be(new Held(0, 0, 0, 0, 0, 0));
        (await NotificationsAsync(member.UserId)).Should().Be(notifications,
            "nothing tells a member who has gone that their connection went");
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Seeded(Guid UserId, string ExternalAccountId, string ExternalEventId);

    /// <summary>
    /// A member with a live calendar connection over the real routes; calendar settings; an entry written
    /// to their calendar; a sync; an authorisation started and never finished; and a provider callback
    /// recorded against the connection.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        var account = $"account-{Guid.NewGuid():N}";

        (await HttpClient.PostAsJsonAsync($"{Root}/oauth/{Calendar}/exchange", new
        {
            code = Factory.Provider.IssueCode(account),
            codeVerifier = Verifier,
            state = await StartAuthorizationAsync(),
            redirectUri = Redirect,
            intent = "link"
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await HttpClient.PutAsJsonAsync($"{Root}/calendar/settings",
            new { enabled = true, defaultCalendarId = "primary" })).EnsureSuccessStatusCode();

        string externalEventId;

        using (var request = new HttpRequestMessage(HttpMethod.Post, $"{Root}/calendar/{Calendar}/events")
               {
                   Content = JsonContent.Create(new
                   {
                       calendarId = "primary",
                       sourceId = $"event-{Guid.NewGuid():N}",
                       sourceKind = "event",
                       title = "Community meeting",
                       startsAt = "2026-09-01T18:00:00+01:00",
                       endsAt = "2026-09-01T20:00:00+01:00",
                       timeZone = "Africa/Lagos",
                       isAllDay = false,
                       location = "Lagos",
                       reminderMinutes = new[] { 30 }
                   })
               })
        {
            request.Headers.Add("Idempotency-Key", $"attempt-{Guid.NewGuid():N}");

            var written = await ReadDataAsync(await HttpClient.SendAsync(request));
            externalEventId = written.GetProperty("externalEventId").GetString()!;
        }

        (await HttpClient.PostAsJsonAsync($"{Root}/calendar/{Calendar}/sync",
            new { calendarId = "primary", direction = "export" })).EnsureSuccessStatusCode();

        // Started and never finished: the member closed the provider's page.
        await StartAuthorizationAsync();

        await AddWebhookRecordAsync(auth.User.Id, account);

        Api.ClearAuthentication();

        return new Seeded(auth.User.Id, account, externalEventId);
    }

    private async Task<string> StartAuthorizationAsync()
    {
        var start = await ReadDataAsync(await HttpClient.PostAsJsonAsync($"{Root}/oauth/{Calendar}/authorize", new
        {
            redirectUri = Redirect,
            codeChallenge = Challenge(Verifier),
            scopes = new[] { "calendar.read", "calendar.write" },
            intent = "link"
        }));

        return start.GetProperty("state").GetString()!;
    }

    /// <summary>A provider callback about the member's connection, as the webhook route records one.</summary>
    private async Task AddWebhookRecordAsync(Guid userId, string account)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        var connection = await db.Set<IntegrationConnection>()
            .SingleAsync(row => row.OwnerId == userId && row.Provider == Calendar);

        db.Set<ProcessedIntegrationWebhook>().Add(ProcessedIntegrationWebhook.Record(
            IntegrationWebhookEventId.New(),
            Calendar,
            $"provider-event-{Guid.NewGuid():N}",
            IntegrationWebhookOutcome.Applied,
            DateTimeOffset.UtcNow,
            eventKind: "calendar.changed",
            externalReference: account,
            connectionId: connection.Id));

        await db.SaveChangesAsync();
    }

    private static string Challenge(string verifier) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private sealed record Held(
        int Connections, int Authorizations, int Links, int Settings, int SyncRuns, int Webhooks);

    /// <summary>What each of the module's six tables holds about one member.</summary>
    private Task<Held> HeldAboutAsync(Seeded member) =>
        Factory.ReadAsync(async db =>
        {
            var userId = member.UserId;

            return new Held(
                await db.Set<IntegrationConnection>().CountAsync(row => row.OwnerId == userId),
                await db.Set<OAuthAuthorizationRequest>().CountAsync(row => row.OwnerId == userId),
                await db.Set<CalendarEventLink>().CountAsync(row => row.OwnerId == userId),
                await db.Set<IntegrationCalendarSettings>().CountAsync(row => row.OwnerId == userId),
                await db.Set<IntegrationSyncRun>().CountAsync(row => row.OwnerId == userId),
                await db.Set<ProcessedIntegrationWebhook>()
                    .CountAsync(row => row.ExternalReference == member.ExternalAccountId));
        });

    private Task<IntegrationConnectionStatus> ConnectionStatusAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<IntegrationConnection>()
            .Where(row => row.OwnerId == userId)
            .Select(row => row.Status)
            .SingleAsync());

    /// <summary>The stored ciphers and key identifier of the member's connection, read off the row.</summary>
    private Task<HashSet<string>> CiphersAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var connection = await db.Set<IntegrationConnection>().SingleAsync(row => row.OwnerId == userId);
            var entry = db.Entry(connection);

            return new HashSet<string?>(
                [
                    entry.Property<string?>("_accessTokenCipher").CurrentValue,
                    entry.Property<string?>("_refreshTokenCipher").CurrentValue,
                    connection.CredentialKeyId
                ])
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
        });

    private Task<int> NotificationsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters()
            .CountAsync(row => row.RecipientUserId == UserId.From(userId)));

    private static async Task<JsonElement> ReadDataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
