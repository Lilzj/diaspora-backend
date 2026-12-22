using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityProgramme.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A community's or an organisation's automation outlives whoever wrote it — 22 Dec 2026.
/// <para>
/// It runs on one person's authority, and stops the next time it would run once that person has lost
/// the role. That is meant: somebody removed must not go on addressing a community. But it was checked
/// against its creator for good, so an administrator who turned it back on had it switched off again at
/// the next run, and the only way out was to write it afresh. And nobody was told: the fact the engine
/// published had no reader.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class AutomationTakeoverTests : PooledIdentityTestBase
{
    private const string Automations = "/api/v1/automations";
    private const string Communities = "/api/v1/communities";
    private const string Organisations = "/api/v1/community-life/organizations";

    /// <summary>The automation's own "tell me" message, as opposed to one about the automation.</summary>
    private const string TellMe = "automation.personal";

    /// <summary>Its message to everybody in the community, which needs one that is open.</summary>
    private const string TellTheCommunity = "automation.community";

    /// <summary>Its message to every member of the organisation, which needs an administrator.</summary>
    private const string TellTheOrganisation = "automation.organization";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public AutomationTakeoverTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task An_administrator_who_turns_a_communitys_automation_back_on_runs_it_under_their_own_authority()
    {
        var owner = await PersonAsync();
        var creator = await PersonAsync();
        var community = await CommunityAsync("Lagos Tech", owner, creator);
        var automation = await CreateAsync(creator, "community", community.Id, "community.memberJoined");

        // While its creator helps to run the community it runs, and "tell me" is them.
        await SomebodyJoinsAsync(community);
        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None);
        (await InboxAsync(creator)).Should().ContainSingle(message => message.RuleKey == TellMe);

        await LeaveAsync(creator, community);
        await SomebodyJoinsAsync(community);

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);

        (await TurnOnAsync(owner, automation)).StatusCode.Should().Be(HttpStatusCode.OK);
        await SomebodyJoinsAsync(community);

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None,
            "the person who turned it on holds the role, whoever wrote it");

        var running = await AutomationAsync(automation);
        running.Status.Should().Be(AutomationStatus.Active);
        running.AttentionReason.Should().BeNull();
        running.CreatedByUserId.Should().Be(UserId.From(creator.Id), "who made it is a record, and stays one");

        (await InboxAsync(owner)).Should().ContainSingle(message => message.RuleKey == TellMe,
            "\"tell me\" is whoever it runs as");
        (await InboxAsync(creator)).Should().ContainSingle(message => message.RuleKey == TellMe,
            "somebody who has left hears nothing more of the community's");
    }

    [Fact]
    public async Task Everybody_who_runs_the_community_is_told_which_automation_stopped_and_what_to_do()
    {
        var owner = await PersonAsync();
        var creator = await PersonAsync();
        var administrator = await PersonAsync();
        var community = await CommunityAsync("Accra Makers", owner, creator, administrator);
        var automation = await CreateAsync(creator, "community", community.Id, "community.memberJoined");

        // Still a member, and no longer an administrator.
        await WithMembershipAsync(community, creator, (membership, _) =>
            membership.RevokeRole(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue());

        var member = await SomebodyJoinsAsync(community);

        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);

        foreach (var told in new[] { owner, administrator })
        {
            var message = (await StoppedAsync(told)).Should().ContainSingle().Subject;

            message.Content.Title.Should().Contain("Welcome new members", "it says which one");
            message.Content.Body.Should().Contain("Accra Makers").And.Contain("turn it on");
            message.PrimaryLink!.Route.Should().Be($"/automation/{automation.Value:D}");
        }

        (await StoppedAsync(creator)).Should().BeEmpty("they can no longer do anything about it");
        (await StoppedAsync(member)).Should().BeEmpty("how the community is run is not every member's business");
    }

    [Fact]
    public async Task A_removed_administrators_automation_never_runs_under_their_name_again()
    {
        var owner = await PersonAsync();
        var creator = await PersonAsync();
        var administrator = await PersonAsync();
        var community = await CommunityAsync("Nairobi Runners", owner, creator, administrator);
        var automation = await CreateAsync(creator, "community", community.Id, "community.memberJoined");

        await LeaveAsync(creator, community);
        await SomebodyJoinsAsync(community);

        // They cannot bring it back themselves, or leave their words in it for whoever does.
        var address = $"{Automations}/{automation.Value}";
        (await TurnOnAsync(creator, automation)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await creator.Client.PatchAsJsonAsync(address, new { name = "Mine again" }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);

        // Once somebody has taken it over it is out of their hands: it is running again, and somebody
        // removed from a community must not be able to change it, pause it or delete it.
        (await TurnOnAsync(administrator, automation)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await creator.Client.GetAsync(address)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await creator.Client.PatchAsJsonAsync(address, new { name = "Mine again" }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await creator.Client.PatchAsJsonAsync($"{address}/status", new { status = "PAUSED" }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await creator.Client.DeleteAsync(address)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // When the one who took it over goes too, it stops again. It does not fall back to whoever wrote
        // it, not even now that they are back and an administrator once more.
        await WithMembershipAsync(community, creator, JoinAsAdministrator);
        await LeaveAsync(administrator, community);
        await SomebodyJoinsAsync(community);

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);
        (await StoppedAsync(creator)).Should().ContainSingle("they run the community again, so they are told too");
    }

    [Fact]
    public async Task An_organisations_automation_is_taken_over_the_same_way_and_its_administrators_are_told()
    {
        var owner = await PersonAsync();
        var creator = await PersonAsync();
        var organiser = await PersonAsync();
        var organisation = await OrganisationAsync(owner);
        var creatorsMembership = await AddAsync(organisation, owner, creator, "Administrator");
        await AddAsync(organisation, owner, organiser, "Organizer");

        var automation = await CreateAsync(creator, "organization", organisation, "organization.memberJoined");

        (await owner.Client.DeleteAsync($"{Organisations}/{organisation}/members/{creatorsMembership}"))
            .EnsureSuccessStatusCode();
        await AddAsync(organisation, owner, await PersonAsync(), "Member");

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);
        (await StoppedAsync(owner)).Should().ContainSingle();
        (await StoppedAsync(creator)).Should().BeEmpty();
        (await StoppedAsync(organiser)).Should().BeEmpty("an organiser cannot turn this one on");

        (await TurnOnAsync(owner, automation)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AddAsync(organisation, owner, await PersonAsync(), "Member");

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Active);
        (await InboxAsync(owner)).Should().ContainSingle(message => message.RuleKey == TellMe);
    }

    /// <summary>
    /// An organiser may still open and pause it, so it was left on: refused at every run, with nobody told.
    /// </summary>
    [Fact]
    public async Task An_administrator_made_an_organiser_stops_their_organisations_automation_like_one_who_left()
    {
        var owner = await PersonAsync();
        var creator = await PersonAsync();
        var administrator = await PersonAsync();
        var organisation = await OrganisationAsync(owner);
        var creatorsMembership = await AddAsync(organisation, owner, creator, "Administrator");
        await AddAsync(organisation, owner, administrator, "Administrator");

        var automation = await CreateAsync(
            creator, "organization", organisation, "organization.memberJoined", "notify.organization");

        // While they are an administrator it reaches everybody.
        await AddAsync(organisation, owner, await PersonAsync(), "Member");
        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None);
        (await InboxAsync(administrator)).Should().ContainSingle(message => message.RuleKey == TellTheOrganisation);

        await ChangeRoleAsync(organisation, owner, creatorsMembership, "Organizer");
        await AddAsync(organisation, owner, await PersonAsync(), "Member");

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled,
            "left on, it would be refused again every time somebody joined");

        foreach (var told in new[] { owner, administrator })
        {
            (await StoppedAsync(told)).Should().ContainSingle()
                .Which.Content.Title.Should().Contain("Welcome new members");
        }

        (await StoppedAsync(creator)).Should().BeEmpty("an organiser cannot turn it back on");
        (await TurnOnAsync(creator, automation)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await TurnOnAsync(administrator, automation)).StatusCode.Should().Be(HttpStatusCode.OK);
        await AddAsync(organisation, owner, await PersonAsync(), "Member");

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Active);
        (await InboxAsync(administrator)).Count(message => message.RuleKey == TellTheOrganisation)
            .Should().Be(2, "one before it stopped and one since, and none in between");
    }

    /// <summary>
    /// What stopping an automation must not cost an organiser. Looking after the ones the organisation has
    /// needs no more than organising does; turning one on needs the role it would run on.
    /// </summary>
    [Fact]
    public async Task An_organiser_can_open_pause_and_delete_an_organisations_automation_and_cannot_turn_one_on()
    {
        var owner = await PersonAsync();
        var organiser = await PersonAsync();
        var organisation = await OrganisationAsync(owner);
        await AddAsync(organisation, owner, organiser, "Organizer");

        var automation = await CreateAsync(owner, "organization", organisation, "organization.memberJoined");
        var address = $"{Automations}/{automation.Value}";

        foreach (var readable in new[]
        {
            $"{Automations}?ownerKind=organization&ownerId={organisation}",
            address,
            $"{address}/audit",
            $"{Automations}/runs?automationId={automation.Value}"
        })
        {
            (await organiser.Client.GetAsync(readable)).StatusCode.Should().Be(HttpStatusCode.OK, readable);
        }

        (await organiser.Client.PatchAsJsonAsync($"{address}/status", new { status = "PAUSED" }, JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Paused);

        (await TurnOnAsync(organiser, automation)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Paused);

        (await organiser.Client.DeleteAsync(address)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.Client.GetAsync(address)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// A community waiting for staff to open it, or suspended, has nobody it may address, and its owner has
    /// lost nothing. Its automation is refused that one time and is ready for the day the community opens.
    /// </summary>
    [Theory]
    [InlineData(CommunityStatus.Pending)]
    [InlineData(CommunityStatus.Suspended)]
    public async Task A_community_that_is_not_open_keeps_its_automation_on(CommunityStatus status)
    {
        var owner = await PersonAsync();
        var community = await CommunityAsync("Kigali Readers", status, owner);
        var automation = await CreateAsync(
            owner, "community", community.Id, "community.memberJoined", "notify.community");

        await AnnounceAJoinAsync(community);

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);

        var waiting = await AutomationAsync(automation);
        waiting.Status.Should().Be(AutomationStatus.Active, "it comes right by itself");
        waiting.AttentionReason.Should().BeNull();
        (await StoppedAsync(owner)).Should().BeEmpty();

        await OpenAsync(community);
        await SomebodyJoinsAsync(community);

        (await LatestRunAsync(automation)).FailureKind.Should().Be(AutomationFailureKind.None);
        (await InboxAsync(owner)).Should().ContainSingle(message => message.RuleKey == TellTheCommunity);
    }

    [Fact]
    public async Task Somebodys_own_automation_that_stops_tells_them()
    {
        var member = await PersonAsync();
        await WithCreatorAsync(member, creator => creator.ApplyStatus(
            CreatorStatus.Contributor, CreatorStatus.Contributor, DateTimeOffset.UtcNow));

        var automation = await CreateAsync(member, "creator", member.Id, "manual.run");

        await WithCreatorAsync(member, creator => creator.ApplyStanding(
            isRestricted: false, isSuspended: true, "Under review", DateTimeOffset.UtcNow));

        (await member.Client.PostAsJsonAsync(
                $"{Automations}/{automation.Value}/run", new { reason = "manual" }, JsonOptions))
            .EnsureSuccessStatusCode();
        await DrainAsync();

        (await AutomationAsync(automation)).Status.Should().Be(AutomationStatus.Disabled);

        var message = (await StoppedAsync(member)).Should().ContainSingle().Subject;
        message.Content.Title.Should().Contain("Welcome new members");
        message.Content.Body.Should().Contain("turn it on");
    }

    // ── The people and the groups ───────────────────────────────────────────────────────────

    private sealed record Person(HttpClient Client, Guid Id);

    private sealed record CommunitySeed(Guid Id, string Slug);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(client, auth.User.Id);
    }

    /// <summary>An open community with its owner and the administrators they appointed.</summary>
    private Task<CommunitySeed> CommunityAsync(string name, Person owner, params Person[] administrators) =>
        CommunityAsync(name, CommunityStatus.Active, owner, administrators);

    /// <summary>The same, as staff have left it. Nobody but its owner can be in one they never opened.</summary>
    private async Task<CommunitySeed> CommunityAsync(
        string name, CommunityStatus status, Person owner, params Person[] administrators)
    {
        var slug = CommunitySlug.FromName($"{name}-{Guid.NewGuid():N}").Value;

        using var scope = Factory.Services.CreateScope();
        var memberships = scope.ServiceProvider.GetRequiredService<ICommunityMembershipRepository>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        var community = CommunityAggregate.Propose(
            CommunityId.New(), slug, name, CommunityType.NationalDiaspora, CommunityVisibility.Public, "NG").Value;

        if (status != CommunityStatus.Pending)
        {
            community.Open();
        }

        community.SetJoinPolicy(false);
        scope.ServiceProvider.GetRequiredService<ICommunityRepository>().Add(community);
        await unitOfWork.SaveChangesAsync();

        memberships.Add(CommunityMembership.Found(
            CommunityMembershipId.New(), community, UserId.From(owner.Id), DateTimeOffset.UtcNow).Value);

        foreach (var administrator in administrators)
        {
            var membership = CommunityMembership.Start(
                CommunityMembershipId.New(), community.Id, UserId.From(administrator.Id),
                CommunityMembershipState.Following).Value;

            JoinAsAdministrator(membership, community);
            memberships.Add(membership);
        }

        if (status == CommunityStatus.Suspended)
        {
            community.Suspend("Under review.").IsSuccess.Should().BeTrue();
        }

        await unitOfWork.SaveChangesAsync();

        // The administrators' own joining is announced before there is an automation to hear it.
        await DrainAsync();

        return new CommunitySeed(community.Id.Value, slug.Value);
    }

    /// <summary>Joins, and is appointed. Whoever runs a community is somebody its members can see.</summary>
    private static void JoinAsAdministrator(CommunityMembership membership, CommunityAggregate community)
    {
        membership.Join(community, requiresApproval: false, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
        membership.SetVisibility(CommunityMembershipVisibility.CommunityOnly);
        membership.Grant(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();
    }

    private async Task<Person> SomebodyJoinsAsync(CommunitySeed community)
    {
        var joiner = await PersonAsync();

        (await joiner.Client.PostAsJsonAsync(
                $"{Communities}/{community.Slug}/membership", new { action = "join" }, JsonOptions))
            .EnsureSuccessStatusCode();

        await DrainAsync();

        return joiner;
    }

    /// <summary>
    /// Says somebody joined a community nobody can join yet. The app cannot get there, so the fact its
    /// automations wait for is published as the community's own module would.
    /// </summary>
    private async Task AnnounceAJoinAsync(CommunitySeed community)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(
            new CommunityMemberJoinedIntegrationEvent
            {
                CommunityId = community.Id,
                MemberId = Guid.NewGuid(),
                JoinedAt = DateTimeOffset.UtcNow,
                JoinedHow = "direct",
                MemberVisibility = "Private"
            });

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        await DrainAsync();
    }

    /// <summary>Staff open it, or lift its suspension.</summary>
    private async Task OpenAsync(CommunitySeed community)
    {
        using var scope = Factory.Services.CreateScope();

        var aggregate = await scope.ServiceProvider.GetRequiredService<ICommunityRepository>()
            .GetAsync(CommunityId.From(community.Id));

        aggregate!.Open().IsSuccess.Should().BeTrue();

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task LeaveAsync(Person person, CommunitySeed community) =>
        (await person.Client.DeleteAsync($"{Communities}/{community.Slug}/membership?action=leave"))
            .EnsureSuccessStatusCode();

    private async Task WithMembershipAsync(
        CommunitySeed community, Person person, Action<CommunityMembership, CommunityAggregate> change)
    {
        using var scope = Factory.Services.CreateScope();
        var id = CommunityId.From(community.Id);

        var aggregate = await scope.ServiceProvider.GetRequiredService<ICommunityRepository>().GetAsync(id);
        var membership = await scope.ServiceProvider.GetRequiredService<ICommunityMembershipRepository>()
            .FindAsync(id, UserId.From(person.Id));

        change(membership!, aggregate!);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        await DrainAsync();
    }

    private static async Task<Guid> OrganisationAsync(Person owner)
    {
        var organisation = await ReadIdAsync(await owner.Client.PostAsJsonAsync(Organisations, new
        {
            name = $"Takeover Association {Guid.NewGuid():N}",
            summary = "A body for the takeover suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other."
        }, JsonOptions), "organizationId");

        (await owner.Client.PostAsJsonAsync($"{Organisations}/{organisation}/publish", new { }, JsonOptions))
            .EnsureSuccessStatusCode();

        return organisation;
    }

    /// <summary>Invites somebody in a role, and has them accept.</summary>
    private async Task<Guid> AddAsync(Guid organisation, Person owner, Person invited, string role)
    {
        var membership = await ReadIdAsync(await owner.Client.PostAsJsonAsync(
            $"{Organisations}/{organisation}/members/invitations",
            new { memberUserId = invited.Id, role }, JsonOptions), "membershipId");

        (await invited.Client.PostAsJsonAsync(
                $"{Organisations}/{organisation}/members/{membership}/decision", new { approve = true }, JsonOptions))
            .EnsureSuccessStatusCode();

        await DrainAsync();

        return membership;
    }

    private static async Task ChangeRoleAsync(Guid organisation, Person by, Guid membership, string role) =>
        (await by.Client.PutAsJsonAsync(
                $"{Organisations}/{organisation}/members/{membership}/role", new { role }, JsonOptions))
            .EnsureSuccessStatusCode();

    private async Task WithCreatorAsync(Person member, Action<CreatorProfile> change)
    {
        using var scope = Factory.Services.CreateScope();
        var creators = scope.ServiceProvider.GetRequiredService<ICreatorProfileRepository>();
        var creator = await creators.FindByUserAsync(member.Id);

        if (creator is null)
        {
            creator = CreatorProfile.Open(CreatorId.New(), member.Id, "Amara Okafor", "NG", DateTimeOffset.UtcNow);
            creators.Add(creator);
        }

        change(creator);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── The automation, and what people were told ───────────────────────────────────────────

    /// <summary>"Welcome new members", switched on. It tells whoever it runs as, unless told otherwise.</summary>
    private static async Task<AutomationId> CreateAsync(
        Person person, string ownerKind, Guid ownerId, string trigger, string action = "notify.self") =>
        AutomationId.From(await ReadIdAsync(await person.Client.PostAsJsonAsync(Automations, new
        {
            name = "Welcome new members",
            scope = new { ownerKind, ownerId },
            trigger = new { key = trigger },
            conditions = Array.Empty<object>(),
            actions = new[] { new { key = action } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }, JsonOptions), "id"));

    private static Task<HttpResponseMessage> TurnOnAsync(Person person, AutomationId automation) =>
        person.Client.PatchAsJsonAsync(
            $"{Automations}/{automation.Value}/status", new { status = "ACTIVE" }, JsonOptions);

    private Task<AutomationDefinition> AutomationAsync(AutomationId automation) =>
        Factory.ReadAsync(db => db.Set<AutomationDefinition>().AsNoTracking()
            .SingleAsync(row => row.Id == automation));

    private async Task<AutomationRun> LatestRunAsync(AutomationId automation)
    {
        var runs = await Factory.ReadAsync(db => db.Set<AutomationRun>().AsNoTracking()
            .Where(row => row.AutomationId == automation)
            .ToListAsync());

        return runs.MaxBy(run => run.StartedAt)!;
    }

    private Task<List<Notification>> InboxAsync(Person person)
    {
        var recipient = UserId.From(person.Id);

        return Factory.ReadAsync(db => db.Set<Notification>().AsNoTracking()
            .Where(row => row.RecipientUserId == recipient)
            .ToListAsync());
    }

    /// <summary>What somebody was told about an automation that stopped.</summary>
    private async Task<List<Notification>> StoppedAsync(Person person) =>
        [.. (await InboxAsync(person)).Where(message => message.Content.Title.Contains("has stopped", StringComparison.Ordinal))];

    /// <summary>Delivers everything queued, however long the collection's shared backlog.</summary>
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

    private static async Task<Guid> ReadIdAsync(HttpResponseMessage response, string property)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").GetProperty(property).GetGuid();
    }
}
