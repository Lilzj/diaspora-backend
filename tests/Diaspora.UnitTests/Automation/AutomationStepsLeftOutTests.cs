using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Modules.Automation;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Mapping;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Contracts.V1.Responses;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Extensibility.Actions;
using Diaspora.Modules.Automation.Extensibility.Scopes;
using Diaspora.Modules.Automation.Observability;
using Diaspora.Modules.Automation.Options;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.Platform.Operations.Scheduling;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// The steps that nothing here carries out — 27 Dec 2026.
/// <para>
/// Five of the twelve were listed as available and left out of every run. So the app offered them, and a member
/// could switch on an automation that did nothing at all.
/// </para>
/// <para>
/// An automation can have such a step beside one that works, and then the other is done all the same. Whatever is
/// said of the first may not stop the second.
/// </para>
/// </summary>
public sealed class AutomationStepsLeftOutTests
{
    private const string TellMe = "notify.self";

    private static readonly DateTimeOffset Now = new(2026, 12, 27, 9, 0, 0, TimeSpan.Zero);

    private readonly UserId _member = UserId.New();

    public static TheoryData<string> LeftOut =>
        ["calendar.addEvent", "calendar.updateEvent", "calendar.removeEvent", "item.save", "open.deepLink"];

    /// <summary>
    /// The catalogue is what the app offers from, and the run is what a member gets. Every step is run for real, on
    /// something that has a date.
    /// </summary>
    [Fact]
    public async Task The_catalogue_says_of_each_step_what_a_run_does_with_it()
    {
        var said = AutomationCatalog.Actions.Values
            .OrderBy(step => step.Key, StringComparer.Ordinal)
            .Select(step => $"{step.Key}: {(step.IsAvailable ? "done" : step.UnavailableReason)}")
            .ToList();

        var done = new List<string>();

        foreach (var key in AutomationCatalog.Actions.Keys.Order(StringComparer.Ordinal))
        {
            var step = (await RunAsync(key)).ActionOutcomes.Should().ContainSingle().Which;

            done.Add($"{key}: {step.Status switch
            {
                AutomationActionOutcomeStatus.Pending or AutomationActionOutcomeStatus.Succeeded => "done",
                _ => step.SuppressionReason ?? step.Message
            }}");
        }

        said.Should().Equal(done);
    }

    [Theory]
    [MemberData(nameof(LeftOut))]
    public void An_automation_of_nothing_else_cannot_be_turned_on(string step)
    {
        var refused = Validate(activating: true, step);

        refused.IsFailure.Should().BeTrue("it would do nothing at all");
        refused.Error.Code.Should().Be(AutomationErrorCodes.ActionUnavailable);
        refused.Error.Description.Should().Contain(AutomationCatalog.FindAction(step)!.UnavailableReason);

        Validate(activating: false, step).IsSuccess.Should().BeTrue("a draft may be kept, and tested");
    }

    /// <summary>
    /// Members have automations like this, from a ready-made one of the app. Whoever paused theirs has to be able to
    /// turn it on again.
    /// </summary>
    [Theory]
    [MemberData(nameof(LeftOut))]
    public void One_that_does_something_else_too_can_be_turned_on(string step)
    {
        Validate(activating: true, TellMe, step).IsSuccess.Should().BeTrue();
        Validate(activating: true, step, TellMe).IsSuccess.Should().BeTrue("the order says nothing about it");
    }

    [Theory]
    [MemberData(nameof(LeftOut))]
    public void The_mark_on_a_saved_one_says_whether_anything_is_done(string step)
    {
        Marked(TellMe).Should().Be("CONNECTED, without nothing");
        Marked(TellMe, step).Should().Be($"PARTIAL, without {step}");
        Marked(step).Should().Be($"BACKEND_GAP, without {step}");
    }

    /// <summary>The dry run says beforehand what turning it on would answer.</summary>
    [Theory]
    [MemberData(nameof(LeftOut))]
    public void The_dry_run_says_why_and_whether_it_can_be_turned_on(string step)
    {
        foreach (var steps in new string[][] { [step], [TellMe, step], [step, TellMe] })
        {
            var parts = AutomationMapper.Dependencies(AnAutomation(steps), NoSources())
                .Where(part => part.Kind == "action")
                .ToList();

            parts.Select(part => part.Label).Should().Equal(steps);

            var leftOut = parts.Single(part => part.Label == step);
            leftOut.State.Should().Be("gap");
            leftOut.Detail.Should().Be(AutomationCatalog.FindAction(step)!.UnavailableReason);

            parts.Exists(part => part.BlocksActivation).Should().Be(
                Validate(activating: true, steps).IsFailure,
                "{0} is answered one way before it is turned on and another way when it is",
                string.Join(" and ", steps));
        }
    }

    private string Marked(params string[] steps)
    {
        AutomationDefinitionResponse saved = AutomationMapper.ToResponse(AnAutomation(steps), NoSources());

        return $"{saved.Support}, without {(saved.GapIds.Count == 0 ? "nothing" : string.Join(", ", saved.GapIds))}";
    }

    private static Result Validate(bool activating, params string[] steps) =>
        new AutomationRuleValidator(Options.Create(new AutomationOptions())).Validate(
            "event.updated",
            null,
            [],
            [.. steps.Select(step => new ActionInput(null, step, "{}"))],
            AutomationOwnerKind.User,
            [],
            activating);

    private static AutomationConditionAvailability NoSources() => new([]);

    private AutomationDefinition AnAutomation(params string[] steps)
    {
        var automation = AutomationDefinition.Create(
            AutomationOwnerKind.User,
            _member.Value,
            "A member",
            _member,
            "Tell me if an event I saved moves",
            string.Empty,
            AutomationSource.Template,
            templateId: "event-changed",
            "event.updated",
            "{}",
            activateImmediately: true,
            Now,
            idempotencyKey: null);

        automation.ReplaceActions(steps.Select(step => ((AutomationActionId?)null, step, "{}")));

        return automation;
    }

    // ── One run ─────────────────────────────────────────────────────────────────────────────

    /// <summary>One step, for a member who may do everything, with the calendar writer that is shipped.</summary>
    private async Task<AutomationRun> RunAsync(string step)
    {
        var authority = Substitute.For<IAutomationScopeAuthority>();
        authority.Handles.Returns([AutomationOwnerKind.User]);
        authority.EvaluateAsync(_member, AutomationOwnerKind.User, _member.Value, Arg.Any<CancellationToken>())
            .Returns(new AutomationScopeGrant(
                CanOwn: true,
                CanManage: true,
                CanReachMembers: true,
                "A member",
                [
                    .. AutomationCatalog.Triggers.Values.Select(trigger => trigger.RequiredCapability)
                        .Concat(AutomationCatalog.Actions.Values.Select(action => action.RequiredCapability))
                        .OfType<string>()
                        .Distinct()
                ]));
        authority.ListRecipientsAsync(
                AutomationOwnerKind.User, _member.Value, Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([UserId.New()]);

        var publisher = Substitute.For<IIntegrationEventPublisher>();
        var automations = Substitute.For<IAutomationRepository>();
        var options = Options.Create(new AutomationOptions());
        var scopes = new AutomationScopeAuthorityResolver([authority]);

        var engine = new AutomationEngine(
            automations,
            Substitute.For<IAutomationRunRepository>(),
            new AutomationActionDispatcher(
                publisher,
                Substitute.For<IAutomationReminderRepository>(),
                scopes,
                new NotConfiguredCalendarWriter(),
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

        var run = await engine.RunOneAsync(
            AnAutomation(step),
            new AutomationTriggerContext
            {
                TriggerKey = "event.updated",
                TriggerEventId = Guid.NewGuid().ToString("N"),
                ConcernedOwnerIds = [_member.Value],
                SubjectType = AutomationSubjectKinds.Event,
                SubjectId = Guid.NewGuid(),
                SubjectTitle = "Harmattan market",
                SubjectMoment = Now.AddDays(7),
                Summary = "Harmattan market has moved.",
                OccurredAt = Now
            },
            AutomationRunReason.DomainEvent,
            isSimulated: false);

        return run!;
    }
}
