using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Automation, registered as <c>AutomationDefinition</c> —
/// 21 Dec 2026.
/// <para>
/// A member's own automations go with everything that ran or was scheduled for them; runs, occurrences
/// and saved-search matches have no foreign key, so each is shown gone by name. What a community owns
/// stays, unchanged, until it would next run: its creator's identifier, and a history that captured the
/// community's name rather than the member's. The shared reminders lose the member's identifier, and one that concerned
/// nobody else is called off rather than left to mean everybody. The erasure announces nothing —
/// <c>AutomationLifecycleChanged</c> would have Analytics write about the member after its own erasure —
/// and a fact about the member afterwards arms nothing for them.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class AutomationPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "AutomationDefinition";
    private const string Automations = "/api/v1/automations";
    private const string Communities = "/api/v1/communities";

    private const string AutomationsDataSet = "automations";
    private const string RunsDataSet = "automation runs";
    private const string OccurrencesDataSet = "scheduled automation runs";
    private const string RemindersDataSet = "reminders";
    private const string SavedSearchesDataSet = "saved searches";
    private const string MatchesDataSet = "saved search matches";
    private const string SharedDataSet = "community and organisation automations you created or changed";
    private const string SharedRemindersDataSet = "reminders shared with other members";
    private const string SharedChangesDataSet = "changes you made to community and organisation automations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public AutomationPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_deletes_the_members_automations_and_everything_run_or_scheduled_for_them()
    {
        var (otherClient, otherId) = await MemberClientAsync();
        var other = await SeedOwnAsync(otherClient, otherId, sharedWith: null);

        var (client, memberId) = await MemberClientAsync();
        var member = await SeedOwnAsync(client, memberId, sharedWith: otherId);
        var community = await SeedCommunityAutomationAsync(client, memberId, "Erasure keeps");

        var lifecycle = await PendingLifecycleAsync();
        var otherBefore = await HeldAboutAsync(otherId, other.SavedSearchId);

        var before = await HeldAboutAsync(memberId, member.SavedSearchId);
        before.Should().Be(new Held(Automations: 2, Runs: 2, Occurrences: 1, Reminders: 1, SavedSearches: 1, Matches: 1),
            "two automations of the member's own, a run of one and of one they deleted, an occurrence, a "
            + "reminder, a saved search and the match found for it");

        var preview = await Factory.PreviewModuleAsync(Module, memberId);

        preview.Outcome(AutomationsDataSet).Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome(RunsDataSet).Should().Be((ErasureOutcome.Deleted, 2),
            "the run of the automation the member deleted earlier goes too");
        preview.Outcome(OccurrencesDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(RemindersDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SavedSearchesDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(MatchesDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SharedDataSet).Should().Be((ErasureOutcome.Retained, 1),
            "the community's automation is kept as it is, and the receipt says so");
        preview.Outcome(SharedRemindersDataSet).Should().Be((ErasureOutcome.Anonymized, 2),
            "the viewing reminder that was the member's alone, and the one shared with another member");

        var erased = await Factory.EraseModuleAsync(Module, memberId);
        preview.ShouldMatchErasure(erased);

        erased.Result(SharedDataSet).Reason.Should().NotBeNullOrWhiteSpace(
            "the receipt says why the community's automation stays");

        // Nothing of the member's is left — no occurrence the scheduler could pick up, no orphaned match.
        (await HeldAboutAsync(memberId, member.SavedSearchId)).Should().Be(new Held(0, 0, 0, 0, 0, 0));

        // The community's automation stays as it was: the same creator, and a history that names the
        // community, the scope the member acted in, rather than the member.
        var kept = await AutomationAsync(community.AutomationId);
        kept.Should().NotBeNull();
        kept!.CreatedByUserId.Should().Be(UserId.From(memberId), "the identifier points at the anonymised account");
        kept.Status.Should().Be(AutomationStatus.Active);
        kept.Audit.Where(entry => entry.ActorUserId == UserId.From(memberId))
            .Should().NotBeEmpty()
            .And.OnlyContain(entry => entry.ActorLabel == "Erasure keeps",
                "the history captured the community's name, which is not the member's to take away");

        // The shared reminders: the member's own is called off with nobody left in it; the shared one
        // keeps its other watcher.
        var alone = await HorizonAsync(member.ViewingId);
        alone.Owners().Should().BeEmpty();
        alone.Status.Should().Be(AutomationOccurrenceStatus.Cancelled,
            "an empty audience means everybody, so a reminder that concerned only the member is called off");

        var shared = await HorizonAsync(member.SharedSubjectId);
        shared.Owners().Should().Equal(otherId);
        shared.Status.Should().Be(AutomationOccurrenceStatus.Pending);

        // Another member's are untouched.
        (await HeldAboutAsync(otherId, other.SavedSearchId)).Should().Be(otherBefore);

        // The erasure announced nothing: Analytics would turn a lifecycle change into a fresh event about
        // the member after its own erasure has run.
        (await PendingLifecycleAsync()).Should().BeEquivalentTo(lifecycle);

        // A second run finds nothing left to do, and still reports the community's automation as kept,
        // because it still is.
        var again = await Factory.EraseModuleAsync(Module, memberId);
        again.Where(result => result.DataSet != SharedDataSet).ToList().ShouldHoldNothing();
        again.Outcome(SharedDataSet).Should().Be((ErasureOutcome.Retained, 1));

        (await Factory.PreviewAccountErasureAsync(memberId)).ModulesWithoutErasureProvider
            .Should().NotContain(Module, "the provider reports the name the module is registered under");
    }

    /// <summary>
    /// A community's automation outlives the member who wrote it, and stops the next time it would run
    /// (22 Dec 2026, PR 4b). Nobody else has turned it on, so it runs on its creator's authority, and that
    /// went with their membership: the next member to join gets nothing sent in the name of somebody who
    /// has gone.
    /// </summary>
    [Fact]
    public async Task A_community_automation_stays_and_stops_at_its_next_run_after_its_creator_is_erased()
    {
        var (_, ownerId) = await MemberClientAsync();
        var (client, creatorId) = await MemberClientAsync();
        var community = await SeedCommunityAutomationAsync(client, creatorId, "Stops running", ownerId);

        // While they are there, it runs for everybody who joins.
        await JoinAsync(community);
        var whileThere = await RunsAsync(community);
        whileThere.Should().NotBeEmpty().And.OnlyContain(run => run.FailureKind == AutomationFailureKind.None);

        (await Factory.PreviewModuleAsync(Module, creatorId)).Result(SharedDataSet).Reason
            .Should().Contain("stops the next time it would run, until somebody there turns it on again");

        // In the order the platform runs them. It is CommunityProgramme's that ends the membership the
        // automation was running on.
        await Factory.EraseModuleAsync(Module, creatorId);
        await Factory.EraseModuleAsync("CommunityProgramme", creatorId);
        await Factory.EraseAccountAsync(creatorId);
        await DrainAsync();

        var kept = await AutomationAsync(community.AutomationId);
        kept!.Status.Should().Be(AutomationStatus.Active, "the erasure itself changes nothing of the community's");
        kept.CreatedByUserId.Should().Be(UserId.From(creatorId));
        kept.Audit.Where(entry => entry.ActorUserId == UserId.From(creatorId))
            .Should().OnlyContain(entry => entry.ActorLabel == "Stops running", "its history is left as it was");

        await JoinAsync(community);

        (await RunsAsync(community)).Should().HaveCount(whileThere.Count + 1)
            .And.ContainSingle(run => run.FailureKind == AutomationFailureKind.PermissionDenied);

        var stopped = await AutomationAsync(community.AutomationId);
        stopped!.Status.Should().Be(AutomationStatus.Disabled);
        stopped.AttentionReason.Should().Be("Whoever turned this on no longer has permission to run it.");

        await JoinAsync(community);
        (await RunsAsync(community)).Should().HaveCount(whileThere.Count + 1, "switched off, it does not try again");
    }

    private async Task JoinAsync(CommunitySeed community)
    {
        var (joiner, _) = await MemberClientAsync();

        (await joiner.PostAsJsonAsync(
                $"{Communities}/{community.Slug}/membership", new { action = "join" }, JsonOptions))
            .EnsureSuccessStatusCode();

        await DrainAsync();
    }

    private Task<List<AutomationRun>> RunsAsync(CommunitySeed community) =>
        Factory.ReadAsync(db => db.Set<AutomationRun>().AsNoTracking()
            .Where(row => row.AutomationId == community.AutomationId)
            .ToListAsync());

    [Fact]
    public async Task Export_gives_back_automations_runs_reminders_saved_searches_and_changes_to_shared_ones()
    {
        var (client, memberId) = await MemberClientAsync();
        await SeedOwnAsync(client, memberId, sharedWith: null);
        await SeedCommunityAutomationAsync(client, memberId, "Exported changes");

        var sections = await Factory.ExportModuleAsync(Module, memberId);

        var automations = sections.Records(AutomationsDataSet);
        automations.Should().HaveCount(2);

        var manual = automations.Should().ContainSingle(row => (string?)row["name"] == "Run me").Subject;
        manual.Keys.Should().Contain(new[] { "trigger", "conditions", "actions", "scope", "schedule", "history" });
        manual["trigger"].Should().BeAssignableTo<IReadOnlyDictionary<string, object?>>()
            .Which["key"].Should().Be("manual.run");
        manual["actions"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle().Which["key"].Should().Be("notify.self");
        manual["history"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Select(entry => entry["action"]).Should().Contain("Created");

        var runs = sections.Records(RunsDataSet);
        runs.Should().HaveCount(2);
        runs.Should().OnlyContain(run => run.ContainsKey("status") && run.ContainsKey("triggerSummary")
            && run.ContainsKey("actions") && run.ContainsKey("conditions"));

        sections.Records(RemindersDataSet).Should().ContainSingle()
            .Which["subjectTitle"].Should().Be("A community meetup");

        var search = sections.Records(SavedSearchesDataSet).Should().ContainSingle().Subject;
        search["name"].Should().Be("Nigerian software");
        search["matches"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle();

        sections.Records(SharedChangesDataSet).Should().NotBeEmpty()
            .And.OnlyContain(change => (string?)change["automationName"] == "Welcome new members");

        sections.AllKeys().Should().NotContain(new[] { "ownerId", "createdByUserId", "actorUserId", "idempotencyKey" });

        (await Factory.ExportAccountAsync(memberId)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// What an automation looked for and found is kept under the automation's own id, with no foreign key either
    /// (24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task What_an_automation_found_is_exported_and_erased_with_it()
    {
        var (client, memberId) = await MemberClientAsync();
        var category = $"kind-{Guid.NewGuid():N}";

        var alert = await ReadDataAsync<IdDto>(await client.PostAsJsonAsync(Automations, new
        {
            name = "A job for me",
            trigger = new { key = "savedSearch.newMatch", parameters = """{"subject":"jobs"}""" },
            conditions = new[] { new { key = "category", @operator = "equals", value = category } },
            actions = new[] { new { key = "notify.self" } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions));

        await Factory.PublishFactsAsync(JobPublished("NG", category));
        await DrainAsync();

        var automation = (await Factory.ExportModuleAsync(Module, memberId)).Records(AutomationsDataSet)
            .Should().ContainSingle().Subject;
        automation["matches"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle().Which["notified"].Should().Be(true);

        (await Factory.PreviewModuleAsync(Module, memberId)).Outcome(MatchesDataSet)
            .Should().Be((ErasureOutcome.Deleted, 1));
        (await Factory.EraseModuleAsync(Module, memberId)).Outcome(MatchesDataSet)
            .Should().Be((ErasureOutcome.Deleted, 1));

        var finder = SavedSearchMatch.FinderId(AutomationId.From(Guid.Parse(alert.Id)));

        (await Factory.ReadAsync(db => db.Set<SavedSearchMatch>().CountAsync(row => row.SavedSearchId == finder)))
            .Should().Be(0);
    }

    /// <summary>
    /// After the erasure, facts about the member arrive as they would: a job application moving, a
    /// viewing being booked. For a member who is still here they run an automation and arm a reminder;
    /// for the erased member they write nothing — no run, and no reminder naming them.
    /// </summary>
    [Fact]
    public async Task Facts_about_the_erased_member_run_nothing_and_arm_nothing_for_them()
    {
        var (otherClient, otherId) = await MemberClientAsync();
        var watching = await CreateAutomationAsync(otherClient, "Tell me", "job.applicationStatusChanged", null);

        var (client, memberId) = await MemberClientAsync();
        await CreateAutomationAsync(client, "Tell me too", "job.applicationStatusChanged", null);

        await Factory.EraseModuleAsync(Module, memberId);
        await Factory.EraseAccountAsync(memberId);
        await DrainAsync();

        var memberViewing = Guid.NewGuid();
        var otherViewing = Guid.NewGuid();

        await Factory.PublishFactsAsync(
            ApplicationStatusChanged(memberId),
            ApplicationStatusChanged(otherId),
            ViewingScheduled(memberViewing, memberId),
            ViewingScheduled(otherViewing, otherId));

        await DrainAsync();

        // The same facts write for a member who is still here.
        (await Factory.ReadAsync(db => db.Set<AutomationRun>()
                .CountAsync(row => row.AutomationId == AutomationId.From(Guid.Parse(watching)))))
            .Should().Be(1);
        (await HorizonAsync(otherViewing)).Owners().Should().Equal(otherId);

        // And nothing for the member who has gone.
        (await Factory.ReadAsync(db => db.Set<AutomationRun>().CountAsync(row => row.OwnerId == memberId)))
            .Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<AutomationSubjectHorizon>()
                .AnyAsync(row => row.SubjectId == memberViewing)))
            .Should().BeFalse("a reminder that would concern only an erased member is not armed");
        (await Factory.ReadAsync(db => db.Set<AutomationSubjectHorizon>()
                .CountAsync(row => row.ConcernedOwnerIds.Contains(memberId.ToString()))))
            .Should().Be(0);
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record OwnSeed(Guid SavedSearchId, Guid ViewingId, Guid SharedSubjectId);

    private sealed record CommunitySeed(AutomationId AutomationId, string Slug);

    /// <summary>
    /// The member's own: two automations, a run of one, a run of a third they then deleted, an occurrence,
    /// a reminder, a saved search with a match, a viewing reminder that is theirs alone, and — when
    /// <paramref name="sharedWith"/> is given — a reminder they share with another member.
    /// </summary>
    private async Task<OwnSeed> SeedOwnAsync(HttpClient client, Guid memberId, Guid? sharedWith)
    {
        var manual = await CreateAutomationAsync(client, "Run me", "manual.run", null);
        await CreateAutomationAsync(client, "Tell me when my application moves", "job.applicationStatusChanged", null);

        await RunAsync(client, manual);

        var deleted = await CreateAutomationAsync(client, "Gone already", "manual.run", null);
        await RunAsync(client, deleted);
        (await client.DeleteAsync($"{Automations}/{deleted}")).EnsureSuccessStatusCode();

        await AddOccurrenceAsync(AutomationId.From(Guid.Parse(manual)), memberId);

        (await client.PostAsJsonAsync($"{Automations}/reminders", new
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

        var search = await ReadDataAsync<IdDto>(await client.PostAsJsonAsync($"{Automations}/saved-searches", new
        {
            subject = "jobs",
            name = "Nigerian software",
            criteria = """{"country":"NG","category":"software"}""",
            querySummary = "Nigerian software",
            alertsEnabled = true,
            alertFrequency = "instant",
            watchFor = new[] { "newMatch" }
        }, JsonOptions));

        await Factory.PublishFactsAsync(JobPublished("NG", "software"));

        var viewing = Guid.NewGuid();
        await Factory.PublishFactsAsync(ViewingScheduled(viewing, memberId));
        await DrainAsync();

        var sharedSubject = Guid.NewGuid();

        if (sharedWith is { } watcher)
        {
            await AddSharedHorizonAsync(sharedSubject, [memberId, watcher]);
        }

        return new OwnSeed(Guid.Parse(search.Id), viewing, sharedSubject);
    }

    /// <summary>
    /// A community the member founded — Owner and Administrator, as founding makes them — and an
    /// automation they created for it.
    /// </summary>
    /// <param name="client">Whoever writes the automation.</param>
    /// <param name="memberId">Their identifier.</param>
    /// <param name="name">The community's name.</param>
    /// <param name="ownedBy">Who owns the community, when the writer only helps to run it.</param>
    private async Task<CommunitySeed> SeedCommunityAutomationAsync(
        HttpClient client, Guid memberId, string name, Guid? ownedBy = null)
    {
        var slug = CommunitySlug.FromName($"{name}-{Guid.NewGuid():N}").Value;

        using (var scope = Factory.Services.CreateScope())
        {
            var communities = scope.ServiceProvider.GetRequiredService<ICommunityRepository>();
            var memberships = scope.ServiceProvider.GetRequiredService<ICommunityMembershipRepository>();
            var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var community = CommunityAggregate.Propose(
                CommunityId.New(), slug, name, CommunityType.NationalDiaspora, CommunityVisibility.Public, "NG").Value;

            community.Open();
            community.SetJoinPolicy(false);
            communities.Add(community);

            await unitOfWork.SaveChangesAsync();

            memberships.Add(CommunityMembership.Found(
                CommunityMembershipId.New(), community, UserId.From(ownedBy ?? memberId), DateTimeOffset.UtcNow).Value);

            if (ownedBy is not null)
            {
                var helper = CommunityMembership.Start(
                    CommunityMembershipId.New(), community.Id, UserId.From(memberId), CommunityMembershipState.Following).Value;

                helper.Join(community, requiresApproval: false, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
                helper.SetVisibility(CommunityMembershipVisibility.CommunityOnly);
                helper.Grant(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();
                community.RecordMemberJoined();
                memberships.Add(helper);
            }

            await unitOfWork.SaveChangesAsync();

            var automation = await CreateAutomationAsync(
                client, "Welcome new members", "community.memberJoined",
                new { ownerKind = "community", ownerId = community.Id.Value });

            return new CommunitySeed(AutomationId.From(Guid.Parse(automation)), slug.Value);
        }
    }

    private async Task AddOccurrenceAsync(AutomationId automationId, Guid ownerId)
    {
        using var scope = Factory.Services.CreateScope();

        var occurrences = scope.ServiceProvider.GetRequiredService<IAutomationOccurrenceRepository>();
        var now = DateTimeOffset.UtcNow;

        occurrences.Add(AutomationOccurrence.Schedule(automationId, ownerId, now.AddDays(1), "UTC", "09:00", now));
        await occurrences.SaveChangesAsync();
    }

    private async Task AddSharedHorizonAsync(Guid subjectId, IReadOnlyList<Guid> owners)
    {
        using var scope = Factory.Services.CreateScope();

        var horizons = scope.ServiceProvider.GetRequiredService<IAutomationSubjectHorizonRepository>();
        var now = DateTimeOffset.UtcNow;

        horizons.Add(AutomationSubjectHorizon.Schedule(
            "listing.expiring", "listing", subjectId, "A listing two members watch",
            now.AddDays(5), now.AddDays(4), "UTC", owners, "{}", "It is about to stop being shown.", now));

        await horizons.SaveChangesAsync();
    }

    private static async Task<string> CreateAutomationAsync(
        HttpClient client, string name, string trigger, object? scope)
    {
        var created = await ReadDataAsync<IdDto>(await client.PostAsJsonAsync(Automations, new
        {
            name,
            scope,
            trigger = new { key = trigger },
            conditions = Array.Empty<object>(),
            actions = new[] { new { key = "notify.self" } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions));

        return created.Id;
    }

    private static async Task RunAsync(HttpClient client, string automationId) =>
        await ReadDataAsync<IdDto>(await client.PostAsJsonAsync(
            $"{Automations}/{automationId}/run",
            new { reason = "manual", idempotencyKey = Guid.NewGuid().ToString("N") },
            JsonOptions));

    private static JobPublishedIntegrationEvent JobPublished(string country, string category) => new()
    {
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        EmployerName = "Acme",
        IsEmployerVerified = true,
        Title = $"{category} role in {country}",
        Slug = Guid.NewGuid().ToString("N"),
        CategoryKey = category,
        Tags = [],
        SkillKeys = [],
        CountryCode = country,
        WorkplaceType = "Remote",
        JobType = "FullTime",
        ExperienceLevel = "Mid",
        OffersVisaSponsorship = false,
        OffersRelocationAssistance = false,
        IsSalaryDisclosed = false,
        VacancyCount = 1,
        IsFirstPublication = true,
        PublishedAt = DateTimeOffset.UtcNow
    };

    private static ApplicationStatusChangedIntegrationEvent ApplicationStatusChanged(Guid candidate) => new()
    {
        ApplicationId = Guid.NewGuid(),
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        CandidateId = Guid.NewGuid(),
        PreviousStatus = "Submitted",
        CurrentStatus = "Shortlisted",
        IsFirstEmployerResponse = true,
        ChangedAt = DateTimeOffset.UtcNow,
        CandidateUserId = candidate
    };

    private static ViewingScheduledIntegrationEvent ViewingScheduled(Guid viewingId, Guid seeker) => new()
    {
        ViewingId = viewingId,
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = seeker,
        ScheduledFor = DateTimeOffset.UtcNow.AddDays(5),
        DurationMinutes = 30,
        IsVirtual = false,
        ScheduledAt = DateTimeOffset.UtcNow
    };

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private sealed record Held(int Automations, int Runs, int Occurrences, int Reminders, int SavedSearches, int Matches);

    /// <summary>What the module holds of one member's own, read by owner and by name.</summary>
    private Task<Held> HeldAboutAsync(Guid userId, Guid savedSearchId) =>
        Factory.ReadAsync(async db =>
        {
            var member = UserId.From(userId);
            var search = SavedSearchId.From(savedSearchId);

            return new Held(
                await db.Set<AutomationDefinition>().CountAsync(row =>
                    row.OwnerKind == AutomationOwnerKind.User
                    && (row.OwnerId == userId || row.CreatedByUserId == member)),
                await db.Set<AutomationRun>().CountAsync(row => row.OwnerId == userId),
                await db.Set<AutomationOccurrence>().CountAsync(row => row.OwnerId == userId),
                await db.Set<AutomationReminder>().CountAsync(row => row.MemberId == member),
                await db.Set<SavedSearch>().CountAsync(row => row.MemberId == member),
                await db.Set<SavedSearchMatch>().CountAsync(row => row.SavedSearchId == search));
        });

    private Task<AutomationDefinition?> AutomationAsync(AutomationId id) =>
        Factory.ReadAsync(db => db.Set<AutomationDefinition>().AsNoTracking()
            .Include(row => row.Audit)
            .FirstOrDefaultAsync(row => row.Id == id));

    private Task<AutomationSubjectHorizon> HorizonAsync(Guid subjectId) =>
        Factory.ReadAsync(db => db.Set<AutomationSubjectHorizon>().AsNoTracking()
            .SingleAsync(row => row.SubjectId == subjectId));

    private async Task<IReadOnlyList<Guid>> PendingLifecycleAsync() =>
        [.. (await Factory.PendingOutboxAsync(typeof(AutomationLifecycleChangedIntegrationEvent).FullName, limit: 500))
            .Select(message => message.MessageId)];

    private async Task<(HttpClient Client, Guid UserId)> MemberClientAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return (client, auth.User.Id);
    }

    /// <summary>
    /// Delivers everything queued, however long the collection's backlog — the rule
    /// <c>AutomationTriggerSourcesTests</c> records for this collection's shared database.
    /// </summary>
    private async Task DrainAsync()
    {
        for (var round = 0; round < 30; round++)
        {
            await Factory.DrainOutboxAsync(maxPasses: 100);

            if ((await Factory.PendingOutboxAsync(limit: 1)).Count == 0)
            {
                return;
            }

            await Task.Delay(250);
        }
    }

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Deserialize<T>(JsonOptions)!;
    }

    private sealed record IdDto(string Id);
}
