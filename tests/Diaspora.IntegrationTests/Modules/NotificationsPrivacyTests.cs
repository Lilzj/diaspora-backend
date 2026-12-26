using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Preferences;
using Diaspora.Modules.Notifications.Domain.Devices;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Notifications — 21 Dec 2026.
/// <para>
/// Everything a member was sent goes, the messages they had already deleted included (owner's decision
/// N2), with every delivery, digest line and device token — purged rather than hidden, so no word of it
/// survives in a soft-deleted row and no deletion event counts the inbox back. What the member set and
/// was sent is in their download, without the push token, the device identifier, or the messages they
/// deleted. Nothing about them is written afterwards: not by an event about them, and not by an old
/// email's unsubscribe link.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class NotificationsPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Notifications";
    private const string Root = "/api/v1/notifications";

    private const string NotificationsDataSet = "notifications";
    private const string DigestsDataSet = "notification digests";
    private const string DevicesDataSet = "devices registered for notifications";
    private const string SettingsDataSet = "notification settings";
    private const string InboxDataSet = "inbox counters";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public NotificationsPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_purges_everything_the_member_was_sent_and_set_and_leaves_others_alone()
    {
        var member = await SeedAsync();
        var other = await SeedAsync();

        var before = await HeldAboutAsync(member.UserId);
        var otherBefore = await HeldAboutAsync(other.UserId);

        before.Notifications.Should().BeGreaterThanOrEqualTo(2, "two subscription notices at least");
        (await DeletedNotificationsAsync(member.UserId)).Should().Be(1, "the member deleted one of them");

        var held = await OwnedRowsOfAsync(member.UserId);
        var tables = await OwnedTablesAsync();

        held.Deliveries.Should().BeGreaterThan(0, "the messages were delivered to the inbox at least");
        held.Entries.Should().Be(1);
        held.Channels.Should().BeGreaterThan(0);
        held.Counters.Should().BeGreaterThan(0);

        var preview = await Factory.PreviewModuleAsync(Module, member.UserId);

        preview.Outcome(NotificationsDataSet).Should().Be((ErasureOutcome.Deleted, before.Notifications),
            "every message, the one the member deleted included");
        preview.Outcome(DigestsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(DevicesDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SettingsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(InboxDataSet).Should().Be((ErasureOutcome.Deleted, 1));

        var erased = await Factory.EraseModuleAsync(Module, member.UserId);
        preview.ShouldMatchErasure(erased);

        // Nothing left, deleted rows included — and no inbox counted back into existence by the save.
        (await HeldAboutAsync(member.UserId)).Should().Be(new Held(0, 0, 0, 0, 0));

        // The rows the aggregates owned went with them: each table is short by exactly the member's rows.
        (await OwnedTablesAsync()).Should().Be(tables.Less(held));

        // Another member's are untouched.
        (await HeldAboutAsync(other.UserId)).Should().Be(otherBefore);

        (await Factory.EraseModuleAsync(Module, member.UserId)).ShouldHoldNothing();

        (await Factory.PreviewAccountErasureAsync(member.UserId)).ModulesWithoutErasureProvider
            .Should().NotContain(Module);
    }

    [Fact]
    public async Task Export_gives_back_the_messages_digests_devices_and_settings_without_tokens_or_deleted_messages()
    {
        var member = await SeedAsync();

        var held = await HeldAboutAsync(member.UserId);
        var sections = await Factory.ExportModuleAsync(Module, member.UserId);

        var notifications = sections.Records(NotificationsDataSet);

        notifications.Should().HaveCount(held.Notifications - 1,
            "the member deleted one message, and a deleted message is not handed back");

        var notification = notifications[^1];

        notification.Keys.Should().Contain(new[]
        {
            "category", "title", "body", "status", "openedAt", "clickedAt", "archivedAt", "isPinned",
            "isStarred", "link", "sourceModule", "deliveries"
        });
        notification["category"].Should().NotBeNull();
        notification["title"].Should().BeOfType<string>().Which.Should().NotBeNullOrWhiteSpace();
        notification["sourceModule"].Should().NotBeNull();

        var deliveries = notification["deliveries"].Should()
            .BeAssignableTo<IEnumerable<Dictionary<string, object?>>>().Subject.ToList();
        deliveries.Should().NotBeEmpty();
        deliveries.Should().OnlyContain(delivery => delivery.ContainsKey("channel") && delivery.ContainsKey("status"));

        // The reminder of their viewing waits for its day. Nobody has sent it to them yet, and the file says so.
        var waiting = notifications.Should().ContainSingle(record => record["sentAt"] == null).Subject;
        waiting["plannedFor"].Should().BeOfType<DateTimeOffset>()
            .Which.Should().BeCloseTo(member.ViewingAt.AddHours(-3), TimeSpan.FromSeconds(1));
        notifications.Should().OnlyContain(record => (record["sentAt"] == null) != (record["plannedFor"] == null));

        var digest = sections.Records(DigestsDataSet).Should().ContainSingle().Subject;
        digest["frequency"].Should().Be("Daily");
        digest["entries"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle().Which["title"].Should().Be("A digest line");

        var device = sections.Records(DevicesDataSet).Should().ContainSingle().Subject;
        device["platform"].Should().Be("Android");
        device["friendlyName"].Should().Be("Pixel");

        var settings = sections.Records(SettingsDataSet).Should().ContainSingle().Subject;
        settings["language"].Should().Be("fr");
        settings["timeZone"].Should().Be("Europe/Paris");

        // The credential and the client's own device string are never handed over, under any key.
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("token", StringComparison.OrdinalIgnoreCase)
            || key.Contains("identifier", StringComparison.OrdinalIgnoreCase));
        sections.AllValues().Should().NotContain(member.PushToken).And.NotContain(member.DeviceIdentifier);

        (await Factory.ExportAccountAsync(member.UserId)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The two events PR 2 found writing about a member after their erasure — an access-state change and
    /// a subscription ending — delivered through the outbox for an erased member and a member who is still
    /// here. The second is written to, so "nothing" for the first is about a path that writes.
    /// </summary>
    [Fact]
    public async Task Events_about_the_erased_member_write_no_notification_and_no_inbox()
    {
        var member = await SeedAsync();
        var other = await SeedAsync();

        await Factory.EraseModuleAsync(Module, member.UserId);
        await Factory.EraseAccountAsync(member.UserId);
        await Factory.DrainOutboxAsync();

        var before = await HeldAboutAsync(other.UserId);

        foreach (var userId in new[] { member.UserId, other.UserId })
        {
            await Factory.PublishFactsAsync(
                new UserAccessStateChangedIntegrationEvent
                {
                    UserId = userId,
                    FromState = "LimitedAccess",
                    ToState = "Suspended",
                    Reason = "PolicyViolation"
                },
                SubscriptionEnded(userId));
        }

        await Factory.DrainOutboxAsync();

        (await HeldAboutAsync(other.UserId)).Notifications.Should().BeGreaterThan(before.Notifications,
            "the same events write for a member who is still here");

        (await HeldAboutAsync(member.UserId)).Should().Be(new Held(0, 0, 0, 0, 0),
            "nothing is written about a member who has gone, and no inbox is made for them");
    }

    /// <summary>
    /// A registration event delivered again after the erasure — at-least-once delivery allows it — seeds
    /// no settings row for the erased member. For a member who is still here and has no row, it does.
    /// </summary>
    [Fact]
    public async Task A_registration_delivered_again_seeds_no_settings_for_an_erased_member()
    {
        var (_, erasedAuth) = await RegisterAndVerifyAsync();
        var (_, keptAuth) = await RegisterAndVerifyAsync();
        await Factory.DrainOutboxAsync();

        var erased = erasedAuth.User.Id;
        var kept = keptAuth.User.Id;

        await Factory.EraseModuleAsync(Module, erased);
        await Factory.EraseAccountAsync(erased);

        // The member who stays loses their settings row too — only the row, not the account — so the
        // same event has something to write for them.
        await Factory.EraseModuleAsync(Module, kept);
        await Factory.DrainOutboxAsync();

        (await SettingsRowsAsync(erased)).Should().Be(0);
        (await SettingsRowsAsync(kept)).Should().Be(0);

        await Factory.PublishFactsAsync(Registered(erased), Registered(kept));
        await Factory.DrainOutboxAsync();

        (await SettingsRowsAsync(kept)).Should().Be(1, "a member with no settings row is given one");
        (await SettingsRowsAsync(erased)).Should().Be(0, "but not a member who has gone");
    }

    /// <summary>
    /// An old email's unsubscribe link, followed after the erasure, answers as it would for anybody and
    /// creates no settings row; the same link for a member who is still here records the choice.
    /// </summary>
    [Fact]
    public async Task An_old_unsubscribe_link_creates_nothing_for_an_erased_member()
    {
        var (_, erasedAuth) = await RegisterAndVerifyAsync();
        var (_, keptAuth) = await RegisterAndVerifyAsync();

        var erased = erasedAuth.User.Id;
        var kept = keptAuth.User.Id;

        var erasedToken = MintUnsubscribeToken(erased, "marketplace");
        var keptToken = MintUnsubscribeToken(kept, "marketplace");

        await Factory.EraseModuleAsync(Module, erased);
        await Factory.EraseAccountAsync(erased);

        using var anonymous = Factory.CreateClient();

        (await anonymous.PostAsJsonAsync($"{Root}/unsubscribe", new { token = erasedToken }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.OK, "the link answers as it would for anybody");

        (await anonymous.PostAsJsonAsync($"{Root}/unsubscribe", new { token = keptToken }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await SettingsRowsAsync(erased)).Should().Be(0, "nothing is recorded for a member who has gone");
        (await SettingsRowsAsync(kept)).Should().Be(1, "the same link records the choice of a member who is here");
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Seeded(Guid UserId, string PushToken, string DeviceIdentifier, DateTimeOffset ViewingAt);

    /// <summary>
    /// A member with two subscription notices on top of whatever registration sent them, one of which
    /// they deleted; a viewing whose reminder waits for its day; a digest, a device, settings, and the inbox the
    /// messages made. Each through the route that writes it, except the digest: assembling one waits for a
    /// schedule's window to come round.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();
        var userId = auth.User.Id;

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        var viewingAt = DateTimeOffset.UtcNow.AddDays(3);
        await Factory.PublishFactsAsync(ViewingAgreed(userId, viewingAt));
        await Factory.DrainOutboxAsync();

        var before = await NotificationIdsAsync(userId);

        await Factory.PublishFactsAsync(SubscriptionEnded(userId), SubscriptionEnded(userId));
        await Factory.DrainOutboxAsync();

        var notices = (await NotificationIdsAsync(userId)).Except(before).ToList();

        notices.Should().HaveCount(2, "a subscription that ended tells its subscriber, once each");

        // One of the two is deleted by the member, the ordinary way: soft, through the inbox route.
        (await client.DeleteAsync($"{Root}/{notices[0].Value}")).EnsureSuccessStatusCode();

        var pushToken = $"push-token-{Guid.NewGuid():N}";
        var deviceIdentifier = $"device-{Guid.NewGuid():N}";

        (await client.PutAsJsonAsync($"{Root}/devices", new
        {
            token = pushToken,
            platform = "Android",
            deviceIdentifier,
            friendlyName = "Pixel"
        }, JsonOptions)).EnsureSuccessStatusCode();

        (await client.PutAsJsonAsync($"{Root}/preferences", new
        {
            push = true,
            email = false,
            categories = new Dictionary<string, bool> { ["marketplace"] = false },
            language = "fr",
            timeZoneId = "Europe/Paris"
        }, JsonOptions)).EnsureSuccessStatusCode();

        await AddDigestAsync(userId, notices[1]);
        await Factory.DrainOutboxAsync();

        return new Seeded(userId, pushToken, deviceIdentifier, viewingAt);
    }

    private Task<List<NotificationId>> NotificationIdsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.RecipientUserId == UserId.From(userId))
            .Select(row => row.Id)
            .ToListAsync());

    private Task<int> DeletedNotificationsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters()
            .CountAsync(row => row.RecipientUserId == UserId.From(userId) && row.IsDeleted));

    private async Task AddDigestAsync(Guid userId, NotificationId line)
    {
        using var scope = Factory.Services.CreateScope();

        var now = DateTimeOffset.UtcNow;

        var digest = NotificationDigest.Assemble(
            NotificationDigestId.New(),
            UserId.From(userId),
            DigestFrequency.Daily,
            now.AddDays(-1),
            now,
            now,
            [DigestEntry.Create(Guid.NewGuid(), line, "marketplace", "A digest line", "Something happened.", "/marketplace", now)]).Value;

        scope.ServiceProvider.GetRequiredService<DiasporaDbContext>().Set<NotificationDigest>().Add(digest);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private string MintUnsubscribeToken(Guid userId, string categoryKey)
    {
        using var scope = Factory.Services.CreateScope();

        return scope.ServiceProvider.GetRequiredService<UnsubscribeTokenFactory>()
            .Create(UserId.From(userId), categoryKey);
    }

    private static UserRegisteredIntegrationEvent Registered(Guid member) => new()
    {
        UserId = member,
        FullName = "Amara Okafor",
        Nationality = "NG",
        CountryOfResidence = "CA",
        PreferredLanguage = "fr"
    };

    private static ViewingScheduledIntegrationEvent ViewingAgreed(Guid member, DateTimeOffset at) => new()
    {
        ViewingId = Guid.NewGuid(),
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = member,
        ScheduledFor = at,
        DurationMinutes = 30,
        IsVirtual = false,
        ScheduledAt = DateTimeOffset.UtcNow
    };

    private static SubscriptionEndedIntegrationEvent SubscriptionEnded(Guid member) => new()
    {
        // A subject of its own each time, so no earlier message can de-duplicate it away.
        SubscriptionId = Guid.NewGuid(),
        SubscriberUserId = member,
        PlanCode = "creator-plus",
        Tier = "Plus",
        Status = "Cancelled",
        Reason = "Cancelled by the member",
        EndedAt = DateTimeOffset.UtcNow
    };

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private sealed record Held(int Notifications, int Digests, int Devices, int Settings, int Inboxes);

    /// <summary>What the module holds about one member, deleted rows included.</summary>
    private Task<Held> HeldAboutAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(userId);

            return new Held(
                await db.Set<Notification>().IgnoreQueryFilters().CountAsync(row => row.RecipientUserId == id),
                await db.Set<NotificationDigest>().IgnoreQueryFilters().CountAsync(row => row.RecipientUserId == id),
                await db.Set<DeviceRegistration>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<NotificationPreference>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<UserInbox>().IgnoreQueryFilters().CountAsync(row => row.UserId == id));
        });

    private Task<int> SettingsRowsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<NotificationPreference>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == UserId.From(userId)));

    private sealed record OwnedRows(
        int Deliveries, int Attempts, int Actions, int Entries, int Channels, int Categories, int Counters)
    {
        public OwnedRows Less(OwnedRows other) => new(
            Deliveries - other.Deliveries,
            Attempts - other.Attempts,
            Actions - other.Actions,
            Entries - other.Entries,
            Channels - other.Channels,
            Categories - other.Categories,
            Counters - other.Counters);
    }

    /// <summary>The rows one member's aggregates own, read through the aggregates.</summary>
    private Task<OwnedRows> OwnedRowsOfAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(userId);

            var notifications = await db.Set<Notification>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RecipientUserId == id).ToListAsync();
            var digests = await db.Set<NotificationDigest>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.RecipientUserId == id).ToListAsync();
            var settings = await db.Set<NotificationPreference>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.UserId == id).ToListAsync();
            var inboxes = await db.Set<UserInbox>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.UserId == id).ToListAsync();

            return new OwnedRows(
                notifications.Sum(row => row.Deliveries.Count),
                notifications.Sum(row => row.Attempts.Count),
                notifications.Sum(row => row.Actions.Count),
                digests.Sum(row => row.Entries.Count),
                settings.Sum(row => row.Channels.Count),
                settings.Sum(row => row.Categories.Count),
                inboxes.Sum(row => row.Categories.Count));
        });

    /// <summary>Every row in each table the module's aggregates own, whoever they belong to.</summary>
    private async Task<OwnedRows> OwnedTablesAsync() =>
        new(
            await Factory.OwnedRowsAsync<NotificationDelivery>(),
            await Factory.OwnedRowsAsync<NotificationDeliveryAttempt>(),
            await Factory.OwnedRowsAsync<NotificationAction>(),
            await Factory.OwnedRowsAsync<DigestEntry>(),
            await Factory.OwnedRowsAsync<ChannelPreference>(),
            await Factory.OwnedRowsAsync<CategoryPreference>(),
            await Factory.OwnedRowsAsync<InboxCategoryCounter>());
}
