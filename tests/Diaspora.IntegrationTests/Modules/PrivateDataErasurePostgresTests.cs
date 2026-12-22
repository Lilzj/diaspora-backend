using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Bookmarks.Domain;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Modules.Integrations.Domain.Calendar;
using Diaspora.Modules.Integrations.Domain.Connections;
using Diaspora.Modules.Integrations.Domain.Enums;
using Diaspora.Modules.Integrations.Domain.Identifiers;
using Diaspora.Modules.Integrations.Domain.Providers;
using Diaspora.Modules.Integrations.Domain.Webhooks;
using Diaspora.Modules.Notifications.Domain.Devices;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Feedback;
using Diaspora.Modules.Recommendations.Domain.Identifiers;
using Diaspora.Modules.Recommendations.Domain.Preferences;
using Diaspora.Modules.Recommendations.Domain.Profiles;
using Diaspora.Modules.Recommendations.Domain.Sets;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.Modules.Recommendations.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The five private-data modules' erasure on PostgreSQL — 21 Dec 2026.
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's own erasure can run them
/// where the platform runs. Their reads lean on translations SQLite and PostgreSQL make differently — a
/// text search through a list of identifiers, a typed identifier matched against a list, an audit trail
/// searched from its automation — and a provider that throws is reported as a failure and carried past,
/// so only a test that reads the receipt sees it. Skipped unless <see cref="PostgresTestDatabase"/>
/// names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PrivateDataErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private static readonly string[] Modules =
        ["AutomationDefinition", "Bookmarks", "Integrations", "Notifications", "Recommendations"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PrivateDataErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_all_five_providers_on_postgres_and_leaves_nothing()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        var memberId = auth.User.Id;
        var member = UserId.From(memberId);

        Api.Authenticate(auth.Tokens.AccessToken);
        await SeedAsync(memberId);
        Api.ClearAuthentication();

        using (var scope = Factory.Services.CreateScope())
        {
            var preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>()
                .PreviewAsync(memberId);

            preview.Failures.Should().NotContain(Modules,
                "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
            preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);
            preview.Results.Where(result => Modules.Contains(result.Module))
                .Should().Contain(result => result.Outcome != ErasureOutcome.NothingHeld,
                    "the member holds something in these modules");
        }

        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(memberId);

            // The caller's save, as the sweep makes it after the service returns.
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().NotContain(Modules,
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        receipt.Results.Should().Contain(result => result.Module == "AutomationDefinition"
            && result.DataSet == "community and organisation automations you created or changed"
            && result.Outcome == ErasureOutcome.Retained
            && !string.IsNullOrWhiteSpace(result.Reason));

        receipt.Results.Should().Contain(result => result.Module == "Integrations"
            && result.DataSet == "connected accounts"
            && result.Outcome == ErasureOutcome.Deleted
            && result.Reason != null && result.Reason.Contains("Google", StringComparison.Ordinal),
            "no provider adapter is configured here, so the revocation cannot be confirmed and the receipt says so");

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

            (await db.Set<Bookmark>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);

            (await db.Set<Notification>().IgnoreQueryFilters().CountAsync(row => row.RecipientUserId == member)).Should().Be(0);
            (await db.Set<DeviceRegistration>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<NotificationPreference>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<UserInbox>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);

            (await db.Set<UserSignal>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<PersonalizationProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<PersonalizationPreference>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<RecommendationFeedback>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);
            (await db.Set<RecommendationSet>().IgnoreQueryFilters().CountAsync(row => row.UserId == member)).Should().Be(0);

            (await db.Set<AutomationDefinition>().CountAsync(row =>
                row.OwnerKind == AutomationOwnerKind.User && row.OwnerId == memberId))
                .Should().Be(0);
            (await db.Set<AutomationRun>().CountAsync(row => row.OwnerId == memberId)).Should().Be(0);
            (await db.Set<AutomationReminder>().CountAsync(row => row.MemberId == member)).Should().Be(0);
            (await db.Set<SavedSearch>().CountAsync(row => row.MemberId == member)).Should().Be(0);
            (await db.Set<AutomationSubjectHorizon>().CountAsync(row => row.ConcernedOwnerIds.Contains(memberId.ToString())))
                .Should().Be(0);
            (await db.Set<AutomationAuditRecord>()
                    .Where(row => row.ActorUserId == member)
                    .Select(row => row.ActorLabel)
                    .Distinct()
                    .ToListAsync())
                .Should().Equal(["Postgres erasure"],
                    "what is left of the member's history is in the community's automation, under the community's name");

            (await db.Set<IntegrationConnection>().CountAsync(row => row.OwnerId == memberId)).Should().Be(0);
            (await db.Set<IntegrationCalendarSettings>().CountAsync(row => row.OwnerId == memberId)).Should().Be(0);
            (await db.Set<ProcessedIntegrationWebhook>().CountAsync(row => row.ExternalReference == $"pg-{memberId:N}"))
                .Should().Be(0);
        }
    }

    /// <summary>Something in each of the five modules, through the route that writes it where there is one.</summary>
    private async Task SeedAsync(Guid memberId)
    {
        var member = UserId.From(memberId);

        // Bookmarks.
        (await HttpClient.PostAsJsonAsync("/api/v1/bookmarks",
            new { targetType = "guide", targetId = Guid.NewGuid().ToString(), note = "Read later" }, JsonOptions))
            .EnsureSuccessStatusCode();

        // Notifications: a message (and so an inbox), a device and settings.
        await Factory.PublishFactsAsync(new SubscriptionEndedIntegrationEvent
        {
            SubscriptionId = Guid.NewGuid(),
            SubscriberUserId = memberId,
            PlanCode = "creator-plus",
            Tier = "Plus",
            Status = "Cancelled",
            EndedAt = DateTimeOffset.UtcNow
        });

        (await HttpClient.PutAsJsonAsync("/api/v1/notifications/devices",
            new { token = $"pg-token-{Guid.NewGuid():N}", platform = "Android", deviceIdentifier = "pg-device" }, JsonOptions))
            .EnsureSuccessStatusCode();

        (await HttpClient.PutAsJsonAsync("/api/v1/notifications/preferences", new { push = true }, JsonOptions))
            .EnsureSuccessStatusCode();

        // Recommendations: signals and the profile built from them, a block, a page and a dismissal.
        (await HttpClient.PostAsJsonAsync("/api/v1/recommendations/signals", new
        {
            signals = new[] { new { kind = "Viewed", key = "immigration", keyKind = "Category", countryCode = "MU" } }
        }, JsonOptions)).EnsureSuccessStatusCode();

        (await HttpClient.PostAsync("/api/v1/recommendations/profile/refresh", null)).EnsureSuccessStatusCode();

        (await HttpClient.PostAsJsonAsync("/api/v1/recommendations/preferences/blocks",
            new { targetType = "Guide", targetId = Guid.NewGuid() }, JsonOptions)).EnsureSuccessStatusCode();

        using (var scope = Factory.Services.CreateScope())
        {
            var now = DateTimeOffset.UtcNow;

            scope.ServiceProvider.GetRequiredService<IRecommendationSetRepository>().Add(RecommendationSet.Generate(
                RecommendationSetId.From(Guid.NewGuid()),
                member,
                RecommendationSurface.Guides,
                [
                    RecommendationItem.Create(
                        Guid.NewGuid(),
                        TargetReference.Create(RecommendationTargetType.Guide, Guid.NewGuid()),
                        0,
                        0.5m,
                        "popularity",
                        RecommendationExplanation.Create(
                            RecommendationReasonCode.MatchesInterests, "reason.interests", "Matches your interests",
                            RecommendationConfidence.Medium))
                ],
                now,
                now.AddHours(1),
                isColdStart: false,
                candidateCount: 1,
                policyExclusionCount: 0,
                generationMilliseconds: 5));

            scope.ServiceProvider.GetRequiredService<IRecommendationFeedbackRepository>().Add(RecommendationFeedback.Record(
                RecommendationFeedbackId.From(Guid.NewGuid()),
                member,
                TargetReference.Create(RecommendationTargetType.Guide, Guid.NewGuid()),
                RecommendationFeedbackKind.Dismissed,
                RecommendationSurface.Guides,
                now));

            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        // Automation: an automation of the member's own and its run, a reminder, a saved search, a
        // viewing reminder that is theirs alone, and an automation they wrote for a community.
        var manual = await ReadIdAsync(await HttpClient.PostAsJsonAsync("/api/v1/automations", new
        {
            name = "Run me",
            trigger = new { key = "manual.run" },
            conditions = Array.Empty<object>(),
            actions = new[] { new { key = "notify.self" } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions));

        await ReadIdAsync(await HttpClient.PostAsJsonAsync($"/api/v1/automations/{manual}/run",
            new { reason = "manual", idempotencyKey = Guid.NewGuid().ToString("N") }, JsonOptions));

        (await HttpClient.PostAsJsonAsync("/api/v1/automations/reminders", new
        {
            subjectKind = "event",
            subjectId = Guid.NewGuid(),
            subjectTitle = "A community meetup",
            subjectMoment = DateTimeOffset.UtcNow.AddDays(3),
            offsetMinutes = 60,
            anchor = "start",
            timeZoneId = "Africa/Lagos",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions)).EnsureSuccessStatusCode();

        await ReadIdAsync(await HttpClient.PostAsJsonAsync("/api/v1/automations/saved-searches", new
        {
            subject = "jobs",
            name = "Nigerian software",
            criteria = """{"country":"NG","category":"software"}""",
            querySummary = "Nigerian software",
            alertsEnabled = true,
            alertFrequency = "instant",
            watchFor = new[] { "newMatch" }
        }, JsonOptions));

        await Factory.PublishFactsAsync(new ViewingScheduledIntegrationEvent
        {
            ViewingId = Guid.NewGuid(),
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            SeekerUserId = memberId,
            ScheduledFor = DateTimeOffset.UtcNow.AddDays(5),
            DurationMinutes = 30,
            IsVirtual = false,
            ScheduledAt = DateTimeOffset.UtcNow
        });

        await SeedCommunityAutomationAsync(memberId);

        // Integrations: a granted connection — no provider adapter is configured on this host, so it is
        // written as the exchange would leave it — its settings, and a provider callback about it.
        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
            var now = DateTimeOffset.UtcNow;

            var connection = IntegrationConnection.Start(
                IntegrationConnectionId.New(), IntegrationOwnerKind.User, memberId, ProviderKey.Parse("calendar.google"), now);

            connection.ApplyGrant(
                new ExternalAccount($"pg-{memberId:N}", "member@example.test"),
                ["calendar.read"],
                "sealed-access",
                "sealed-refresh",
                "pg-key",
                now.AddHours(1),
                now);

            db.Set<IntegrationConnection>().Add(connection);

            db.Set<ProcessedIntegrationWebhook>().Add(ProcessedIntegrationWebhook.Record(
                IntegrationWebhookEventId.New(),
                "calendar.google",
                $"pg-event-{Guid.NewGuid():N}",
                IntegrationWebhookOutcome.Applied,
                now,
                eventKind: "calendar.changed",
                externalReference: $"pg-{memberId:N}",
                connectionId: connection.Id));

            await db.SaveChangesAsync();
        }

        (await HttpClient.PutAsJsonAsync("/api/v1/integrations/calendar/settings",
            new { enabled = true, defaultCalendarId = "primary" }, JsonOptions)).EnsureSuccessStatusCode();

        await Factory.DrainOutboxAsync();
    }

    private async Task SeedCommunityAutomationAsync(Guid memberId)
    {
        var slug = CommunitySlug.FromName($"Postgres erasure-{Guid.NewGuid():N}").Value;

        using (var scope = Factory.Services.CreateScope())
        {
            var communities = scope.ServiceProvider.GetRequiredService<ICommunityRepository>();
            var memberships = scope.ServiceProvider.GetRequiredService<ICommunityMembershipRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var community = CommunityAggregate.Propose(
                CommunityId.New(), slug, "Postgres erasure", CommunityType.NationalDiaspora, CommunityVisibility.Public, "NG").Value;

            community.Open();
            communities.Add(community);
            await unitOfWork.SaveChangesAsync();

            memberships.Add(CommunityMembership.Found(
                CommunityMembershipId.New(), community, UserId.From(memberId), DateTimeOffset.UtcNow).Value);
            await unitOfWork.SaveChangesAsync();

            await ReadIdAsync(await HttpClient.PostAsJsonAsync("/api/v1/automations", new
            {
                name = "Welcome new members",
                scope = new { ownerKind = "community", ownerId = community.Id.Value },
                trigger = new { key = "community.memberJoined" },
                conditions = Array.Empty<object>(),
                actions = new[] { new { key = "notify.self" } },
                status = "ACTIVE",
                idempotencyKey = Guid.NewGuid().ToString("N")
            }, JsonOptions));
        }
    }

    private static async Task<string> ReadIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").GetProperty("id").GetString()!;
    }
}
