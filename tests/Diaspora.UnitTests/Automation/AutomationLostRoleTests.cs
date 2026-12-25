using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.Events;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Extensibility.Actions;
using Diaspora.Modules.Automation.Extensibility.Scopes;
using Diaspora.Modules.Automation.Observability;
using Diaspora.Modules.Automation.Options;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.CommunityLife.Extensibility.Automation;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Modules.CommunityProgramme.Extensibility.Automation;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.Platform.Operations.Scheduling;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// What a group's automation does once the person it runs as has a lesser role — 22 Dec 2026.
/// <para>
/// The engine asked only whether they could own it, and an organiser can. So an administrator made an
/// organiser left one running whose broadcast was refused at every run, and nobody was told.
/// </para>
/// <para>
/// The engine and both groups' authorities are the real ones, because the defect was in what the one took
/// the other's answer to mean.
/// </para>
/// </summary>
public sealed class AutomationLostRoleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly UserId _person = UserId.New();
    private readonly List<IIntegrationEvent> _published = [];
    private readonly IAutomationRunRepository _runs = Substitute.For<IAutomationRunRepository>();

    /// <summary>
    /// "Tell me" as well as "tell everyone": every trigger an organisation can use asks for the role, so
    /// neither is something an organiser could turn on.
    /// </summary>
    [Theory]
    [InlineData(MembershipRole.Organizer, "notify.organization")]
    [InlineData(MembershipRole.Organizer, "notify.self")]
    [InlineData(MembershipRole.Moderator, "notify.organization")]
    [InlineData(MembershipRole.Member, "notify.organization")]
    public async Task An_organisations_stops_when_its_person_is_no_longer_an_administrator(
        MembershipRole role, string action)
    {
        var (automation, run) = await RunAsync(Organisation(role), action);

        ShouldHaveStopped(automation, run);
    }

    [Theory]
    [InlineData(MembershipRole.Administrator, "notify.organization")]
    [InlineData(MembershipRole.Administrator, "notify.self")]
    [InlineData(MembershipRole.Owner, "notify.organization")]
    public async Task An_organisations_goes_on_running_for_an_administrator(MembershipRole role, string action)
    {
        var (automation, run) = await RunAsync(Organisation(role), action);

        run.FailureKind.Should().Be(AutomationFailureKind.None);
        ShouldStillBeOn(automation);
        Published<AutomationDeliveryRequestedIntegrationEvent>().Should().ContainSingle();
    }

    [Theory]
    [InlineData(CommunityMembershipRole.Moderator)]
    [InlineData(CommunityMembershipRole.Ambassador)]
    [InlineData(CommunityMembershipRole.Member)]
    public async Task A_communitys_stops_when_its_person_is_no_longer_an_administrator(CommunityMembershipRole role)
    {
        var community = Community();
        community.Open().IsSuccess.Should().BeTrue();

        var membership = CommunityMembership.Start(
            CommunityMembershipId.New(), community.Id, _person, CommunityMembershipState.Following).Value;

        membership.Join(community, requiresApproval: false, Now).IsSuccess.Should().BeTrue();
        membership.SetVisibility(CommunityMembershipVisibility.CommunityOnly);
        membership.Grant(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();
        membership.RevokeRole(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();
        membership.Grant(role).IsSuccess.Should().BeTrue();

        var (automation, run) = await RunAsync(RunBy(community, membership), "notify.community");

        ShouldHaveStopped(automation, run);
    }

    /// <summary>
    /// A run that was kept is not run again, so whatever it stops is kept with it (24 Dec 2026). Otherwise the
    /// automation could stay on without anybody being told.
    /// </summary>
    [Fact]
    public async Task The_run_and_what_it_stops_are_kept_in_one_save()
    {
        var toldBySave = new List<int>();
        _runs.WhenForAnyArgs(runs => runs.SaveChangesAsync(default))
            .Do(_ => toldBySave.Add(Published<AutomationNeedsAttentionIntegrationEvent>().Count()));

        var (automation, run) = await RunAsync(Organisation(MembershipRole.Organizer), "notify.organization");

        ShouldHaveStopped(automation, run);
        toldBySave.Should().Equal(1);
    }

    /// <summary>
    /// Its owner has lost nothing. There is nobody to address until staff open it, which comes right by
    /// itself, so the one broadcast is refused in the community's own words and the automation stays on.
    /// </summary>
    [Theory]
    [InlineData(CommunityStatus.Pending, "has not been opened yet")]
    [InlineData(CommunityStatus.Suspended, "is suspended")]
    public async Task A_community_that_cannot_be_addressed_yet_keeps_its_automation_on(
        CommunityStatus status, string reason)
    {
        var community = Community();
        var owner = CommunityMembership.Found(CommunityMembershipId.New(), community, _person, Now).Value;

        if (status == CommunityStatus.Suspended)
        {
            community.Open().IsSuccess.Should().BeTrue();
            community.Suspend("Under review.").IsSuccess.Should().BeTrue();
        }

        community.Status.Should().Be(status);

        var (automation, run) = await RunAsync(RunBy(community, owner), "notify.community");

        run.FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);
        run.FailureMessage.Should().Contain(reason);
        ShouldStillBeOn(automation);
        Published<AutomationDeliveryRequestedIntegrationEvent>().Should().BeEmpty();
    }

    private void ShouldHaveStopped(AutomationDefinition automation, AutomationRun run)
    {
        run.Status.Should().Be(AutomationRunStatus.Failed);
        run.FailureKind.Should().Be(AutomationFailureKind.PermissionDenied);

        automation.Status.Should().Be(AutomationStatus.Disabled, "left on, it would be refused at every run");

        // This is what the group's administrators are told from.
        Published<AutomationNeedsAttentionIntegrationEvent>().Should().ContainSingle()
            .Which.Should().Match<AutomationNeedsAttentionIntegrationEvent>(stop =>
                stop.AutomationId == automation.Id.Value && stop.WasDisabled);

        Published<AutomationDeliveryRequestedIntegrationEvent>().Should().BeEmpty();
    }

    private void ShouldStillBeOn(AutomationDefinition automation)
    {
        automation.Status.Should().Be(AutomationStatus.Active);
        automation.AttentionReason.Should().BeNull();
        Published<AutomationNeedsAttentionIntegrationEvent>().Should().BeEmpty();
    }

    private IEnumerable<T> Published<T>() => _published.OfType<T>();

    // ── The groups ──────────────────────────────────────────────────────────────────────────

    /// <summary>A group, the trigger its automation waits for, and the module that answers for it.</summary>
    private sealed record Group(
        AutomationOwnerKind Kind, Guid Id, string Trigger, IAutomationScopeAuthority Authority);

    private Group Organisation(MembershipRole role)
    {
        var organisation = Organization.Draft(
            OrganizationId.From(Guid.NewGuid()),
            UserId.New(),
            OrganizationName.Create("Yaba Nigerian Association").Value,
            CommunityLifeSlug.Create("yaba-nigerian-association").Value,
            CommunityLifeDescription.Create("A community body.").Value,
            "place-of-worship",
            CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
            Now).Value;

        var membership = OrganizationMembership.Open(
            OrganizationMembershipId.From(Guid.NewGuid()),
            organisation.Id,
            _person,
            MembershipStatus.Active,
            MembershipRole.Administrator,
            Guid.NewGuid(),
            Now).Value;

        membership.ChangeRole(role, Now, UserId.New()).IsSuccess.Should().BeTrue();

        var organisations = Substitute.For<IOrganizationRepository>();
        organisations.GetAsync(organisation.Id, Arg.Any<CancellationToken>()).Returns(organisation);

        var memberships = Substitute.For<IOrganizationMembershipRepository>();
        memberships.FindCurrentAsync(organisation.Id, _person, Arg.Any<CancellationToken>()).Returns(membership);

        // One member to tell, on the first page.
        var audience = Substitute.For<IOrganizationMembershipAudience>();
        audience.ListCurrentMemberPageAsync(
                organisation.Id, Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([Guid.NewGuid()]);

        return new Group(
            AutomationOwnerKind.Organization,
            organisation.Id.Value,
            "organization.memberJoined",
            new OrganizationAutomationAuthority(organisations, memberships, audience));
    }

    private static CommunityAggregate Community() =>
        CommunityAggregate.Propose(
            CommunityId.New(),
            CommunitySlug.FromName("Ewe Association").Value,
            "Ewe Association",
            CommunityType.NationalDiaspora,
            CommunityVisibility.Public,
            "GH").Value;

    private Group RunBy(CommunityAggregate community, CommunityMembership membership)
    {
        var communities = Substitute.For<ICommunityRepository>();
        communities.GetAsync(community.Id, Arg.Any<CancellationToken>()).Returns(community);

        var memberships = Substitute.For<ICommunityMembershipRepository>();
        memberships.FindAsync(community.Id, _person, Arg.Any<CancellationToken>()).Returns(membership);

        return new Group(
            AutomationOwnerKind.Community,
            community.Id.Value,
            "community.memberJoined",
            new CommunityAutomationAuthority(communities, memberships));
    }

    // ── One run ─────────────────────────────────────────────────────────────────────────────

    private async Task<(AutomationDefinition Automation, AutomationRun Run)> RunAsync(Group group, string action)
    {
        var automation = AutomationDefinition.Create(
            group.Kind,
            group.Id,
            "Ewe Association",
            _person,
            "Welcome new members",
            string.Empty,
            AutomationSource.Builder,
            null,
            group.Trigger,
            "{}",
            activateImmediately: true,
            Now,
            null);

        automation.ReplaceActions([((AutomationActionId?)null, action, "{}")]);

        var publisher = Substitute.For<IIntegrationEventPublisher>();
        await publisher.PublishAsync(
            Arg.Do<IIntegrationEvent>(_published.Add), Arg.Any<CancellationToken>());

        var run = await Engine(group.Authority, publisher).RunOneAsync(
            automation,
            new AutomationTriggerContext
            {
                TriggerKey = group.Trigger,
                TriggerEventId = Guid.NewGuid().ToString("N"),
                ConcernedOwnerIds = [group.Id],
                Summary = "Somebody new joined.",
                OccurredAt = Now
            },
            AutomationRunReason.DomainEvent,
            isSimulated: false);

        return (automation, run!);
    }

    private AutomationEngine Engine(IAutomationScopeAuthority authority, IIntegrationEventPublisher publisher)
    {
        var automations = Substitute.For<IAutomationRepository>();
        var options = Options.Create(new AutomationOptions());
        var scopes = new AutomationScopeAuthorityResolver([new SelfOnlyScopeAuthority(), authority]);

        return new AutomationEngine(
            automations,
            _runs,
            new AutomationActionDispatcher(
                publisher,
                Substitute.For<IAutomationReminderRepository>(),
                scopes,
                Substitute.For<IAutomationCalendarWriter>(),
                options,
                NullLogger<AutomationActionDispatcher>.Instance),
            new AutomationConditionResolver([], NullLogger<AutomationConditionResolver>.Instance),
            scopes,
            new AutomationRunReporter(automations, publisher, NullLogger<AutomationRunReporter>.Instance),
            new AutomationFailureClassifier(Substitute.For<IFailureClassifier>()),
            publisher,
            Substitute.For<IDistributedLock>(),
            Substitute.For<ICorrelationContext>(),
            new FakeClock(Now),
            options,
            NullLogger<AutomationEngine>.Instance);
    }
}
