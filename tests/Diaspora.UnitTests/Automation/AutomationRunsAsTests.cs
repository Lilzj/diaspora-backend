using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Modules.Automation;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Extensibility.Scopes;
using Diaspora.Modules.Automation.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// Whose authority an automation runs on — 22 Dec 2026.
/// <para>
/// A group's ran on its creator's for good. Once they had left, an administrator could turn it back on,
/// and the next run switched it off again, because turning it on changed nothing about who it ran as.
/// </para>
/// </summary>
public sealed class AutomationRunsAsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private static readonly AutomationOwnerKind[] Groups =
        [AutomationOwnerKind.Community, AutomationOwnerKind.Organization];

    private readonly UserId _creator = UserId.New();
    private readonly UserId _administrator = UserId.New();

    [Theory]
    [InlineData(AutomationOwnerKind.Community)]
    [InlineData(AutomationOwnerKind.Organization)]
    public void A_groups_automation_runs_as_whoever_wrote_it_until_somebody_turns_it_on(AutomationOwnerKind owner)
    {
        var automation = Running(owner);

        automation.RunsAs().Should().Be(_creator);
        automation.HasBeenTakenOver().Should().BeFalse();
    }

    [Theory]
    [InlineData(AutomationOwnerKind.Community)]
    [InlineData(AutomationOwnerKind.Organization)]
    public void Turning_it_on_puts_it_on_that_persons_authority_and_keeps_who_wrote_it(AutomationOwnerKind owner)
    {
        var automation = Stopped(owner);

        TurnOn(automation, _administrator);

        automation.RunsAs().Should().Be(_administrator);
        automation.HasBeenTakenOver().Should().BeTrue();
        automation.CreatedByUserId.Should().Be(_creator);
    }

    [Fact]
    public void Pausing_it_or_changing_its_wording_does_not()
    {
        var automation = Running(AutomationOwnerKind.Community);

        automation.RecordUpdate(_administrator, "Ewe Association", Now);
        automation.TransitionTo(AutomationStatus.Paused, _administrator, "Ewe Association", Now)
            .Should().BeTrue();

        automation.RunsAs().Should().Be(_creator, "neither act says run this for us");
        automation.HasBeenTakenOver().Should().BeFalse();
    }

    /// <summary>
    /// A request to turn on what is already on changes nothing, so it cannot quietly move the automation
    /// onto somebody who only meant to check that it was running.
    /// </summary>
    [Fact]
    public void Turning_on_one_that_is_already_on_does_not_move_it()
    {
        var automation = Running(AutomationOwnerKind.Community);

        TurnOn(automation, _administrator);

        automation.RunsAs().Should().Be(_creator);
    }

    [Fact]
    public void Whoever_wrote_it_can_take_it_back()
    {
        var automation = Stopped(AutomationOwnerKind.Community);
        TurnOn(automation, _administrator);
        automation.FlagForAttention("They left.", disable: true, Now);

        automation.RunsAs().Should().Be(_administrator, "being switched off is not a handover");

        TurnOn(automation, _creator);

        automation.RunsAs().Should().Be(_creator);
        automation.HasBeenTakenOver().Should().BeFalse();
    }

    [Theory]
    [InlineData(AutomationOwnerKind.User)]
    [InlineData(AutomationOwnerKind.Creator)]
    [InlineData(AutomationOwnerKind.Seller)]
    public void Somebodys_own_always_runs_as_them(AutomationOwnerKind owner)
    {
        var member = UserId.New();
        var automation = Create(owner, member.Value, member, activateImmediately: false);

        TurnOn(automation, member);

        automation.RunsAs().Should().Be(member);
        automation.RunsAsUserId.Should().BeNull("their own needs no second record of who they are");
        automation.HasBeenTakenOver().Should().BeFalse();
    }

    /// <summary>
    /// Somebody who has left can still find and stop what they wrote, as long as it is still theirs. Once
    /// another member has turned it on it runs for them, and a removed moderator must not be able to
    /// pause or delete it.
    /// </summary>
    [Fact]
    public async Task Whoever_wrote_it_keeps_their_way_in_only_until_somebody_else_turns_it_on()
    {
        var automation = Stopped(AutomationOwnerKind.Community);

        // Nobody holds a role anywhere, so what is left is what writing it still allows.
        var access = new AutomationAccessService(
            new AutomationScopeAuthorityResolver([new SelfOnlyScopeAuthority()]),
            Substitute.For<IAutomationRepository>(),
            Substitute.For<ICurrentUser>(),
            Options.Create(new AutomationOptions()));

        (await access.AuthorizeAutomationAsync(_creator, automation, requireManage: false))
            .IsSuccess.Should().BeTrue();

        TurnOn(automation, _administrator);

        (await access.AuthorizeAutomationAsync(_creator, automation, requireManage: false))
            .IsFailure.Should().BeTrue();
    }

    /// <summary>
    /// Turning one on is only a safe handover because it needs the role: the validator refuses anybody the
    /// group has not given the capability its triggers ask for.
    /// </summary>
    [Fact]
    public void Every_trigger_a_group_can_use_asks_for_the_role()
    {
        var offered = AutomationCatalog.Triggers.Values
            .Where(trigger => trigger.AllowedOwners.Intersect(Groups).Any())
            .ToList();

        offered.Should().Contain(trigger => trigger.Key == "community.memberJoined")
            .And.OnlyContain(trigger => trigger.RequiredCapability != null);
    }

    /// <summary>
    /// The engine asks for the trigger's capability at every run, and switches a group's automation off once
    /// whoever it runs as has lost it. An action that asked for a different one could be refused at every run
    /// instead, with nobody told.
    /// </summary>
    [Theory]
    [InlineData(AutomationOwnerKind.Community, "automations.community")]
    [InlineData(AutomationOwnerKind.Organization, "automations.organization")]
    public void Nothing_a_group_can_do_asks_for_more_than_its_triggers_do(AutomationOwnerKind group, string role)
    {
        AutomationCatalog.Triggers.Values
            .Where(trigger => trigger.AllowedOwners.Contains(group))
            .Should().NotBeEmpty().And.OnlyContain(trigger => trigger.RequiredCapability == role);

        AutomationCatalog.Actions.Values
            .Where(action => action.AllowedOwners.Contains(group) && action.RequiredCapability != null)
            .Should().NotBeEmpty().And.OnlyContain(action => action.RequiredCapability == role);
    }

    /// <summary>
    /// A balance, a subscription or a set of figures is read for whoever the automation runs as. On a
    /// group's, any other administrator could move the threshold and learn it from which runs went ahead.
    /// </summary>
    [Fact]
    public void A_groups_automation_cannot_ask_about_one_persons_own_figures()
    {
        var personal = AutomationCatalog.Conditions.Values
            .Where(condition => condition.ExternalSource is not null)
            .ToList();

        personal.Should().Contain(condition => condition.Key == "walletBalance");

        foreach (var condition in personal)
        {
            RefusalOf(condition, AutomationOwnerKind.Community, "community.memberJoined", "automations.community")
                .Should().Be(AutomationErrorCodes.OwnerNotAllowed, condition.Key);

            RefusalOf(condition, AutomationOwnerKind.Organization, "organization.registrationReceived",
                    "automations.organization")
                .Should().Be(AutomationErrorCodes.OwnerNotAllowed, condition.Key);
        }
    }

    private static string? RefusalOf(
        ConditionCatalogEntry condition, AutomationOwnerKind owner, string trigger, string capability)
    {
        var result = new AutomationRuleValidator(Options.Create(new AutomationOptions())).Validate(
            trigger,
            null,
            [new ConditionInput(null, condition.Key, condition.Operators[0], "1", null)],
            [new ActionInput(null, "notify.self", "{}")],
            owner,
            [capability],
            activating: true);

        return result.IsFailure ? result.Error.Code : null;
    }

    private static void TurnOn(AutomationDefinition automation, UserId actor) =>
        automation.TransitionTo(AutomationStatus.Active, actor, "Ewe Association", Now).Should().BeTrue();

    private AutomationDefinition Running(AutomationOwnerKind owner) =>
        Create(owner, Guid.NewGuid(), _creator, activateImmediately: true);

    private AutomationDefinition Stopped(AutomationOwnerKind owner)
    {
        var automation = Running(owner);
        automation.FlagForAttention("They left.", disable: true, Now);
        return automation;
    }

    private static AutomationDefinition Create(
        AutomationOwnerKind owner, Guid ownerId, UserId createdBy, bool activateImmediately) =>
        AutomationDefinition.Create(
            owner,
            ownerId,
            "Ewe Association",
            createdBy,
            "Welcome new members",
            string.Empty,
            AutomationSource.Builder,
            null,
            "manual.run",
            "{}",
            activateImmediately,
            Now,
            null);
}
