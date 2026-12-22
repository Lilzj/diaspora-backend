using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Events;
using Diaspora.Modules.Automation.Application.Engine;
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
using Diaspora.Modules.Community.Integration;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Policies;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Creator.Extensibility.Automation;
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

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// What a creator's automation does once their verification has ended — 22 Dec 2026.
/// <para>
/// An approval ends by itself after a year. From then on the message to their followers was refused at every
/// run, the automation stayed on, and nobody told them. It still stays on, because its steps for the creator
/// alone work and one who is verified again has the other back. What is new is that they are told, once.
/// </para>
/// <para>
/// The engine, the creator's own standing and the module that answers for it are the real ones, because the
/// defect was in what the first took the last to mean.
/// </para>
/// </summary>
public sealed class AutomationUnverifiedCreatorTests
{
    private const string TellThem = "notify.self";
    private const string TellTheirFollowers = "notify.followers";

    /// <summary>How many people follow the creator, and so how many one run messages.</summary>
    private const int Followers = 2;

    private readonly FakeClock _clock = new(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
    private readonly List<IIntegrationEvent> _published = [];
    private readonly CreatorProfile _creator;
    private readonly AutomationEngine _engine;

    public AutomationUnverifiedCreatorTests()
    {
        _creator = CreatorProfile.Open(CreatorId.New(), Guid.NewGuid(), "Ama Serwaa", "GH", _clock.UtcNow);
        _creator.RecordActivity(CreatorActivityTypes.PostPublished, 1, _clock.UtcNow);
        Verified(true);

        _engine = Engine();
    }

    [Fact]
    public async Task They_are_told_once_that_their_followers_are_not_being_messaged_and_it_stays_on()
    {
        var automation = Automation(TellTheirFollowers);

        await RunAsync(automation);
        ToTheirFollowers().Should().Be(Followers);

        Verified(false);
        await RunAsync(automation, times: 3);

        ToTheirFollowers().Should().Be(Followers, "nobody is messaged for a creator who is not verified");
        Told().Should().ContainSingle("it was refused three times, and they need telling once")
            .Which.Should().Match<AutomationNeedsAttentionIntegrationEvent>(fact =>
                fact.AutomationId == automation.Id.Value && !fact.WasDisabled);

        automation.Status.Should().Be(AutomationStatus.Active);
        automation.AttentionReason.Should().Contain("your followers were not messaged");
    }

    [Fact]
    public async Task Its_steps_for_the_creator_alone_go_on_working()
    {
        var automation = Automation(TellThem, TellTheirFollowers);

        Verified(false);
        await RunAsync(automation, times: 3);

        SentTo("owner").Should().Be(3);
        ToTheirFollowers().Should().Be(0);
        Told().Should().ContainSingle();
        automation.Status.Should().Be(AutomationStatus.Active);
    }

    [Fact]
    public async Task Verified_again_they_reach_their_followers_and_hear_no_more_about_it()
    {
        var automation = Automation(TellTheirFollowers);

        Verified(false);
        await RunAsync(automation, times: 2);

        Verified(true);
        await RunAsync(automation, times: 2);

        ToTheirFollowers().Should().Be(2 * Followers);
        automation.AttentionReason.Should().BeNull("nothing it does is refused any more");
        Told().Should().ContainSingle("that is over");

        // The next approval ends too, and that is news.
        Verified(false);
        await RunAsync(automation, times: 2);

        Told().Should().HaveCount(2);
    }

    /// <summary>An automation runs under one creator's standing, and a sanction takes all of it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task One_who_is_suspended_or_restricted_still_has_it_switched_off(bool suspended, bool toldBefore)
    {
        var automation = Automation(TellThem, TellTheirFollowers);

        if (toldBefore)
        {
            Verified(false);
            await RunAsync(automation);
            _published.Clear();
        }

        _creator.ApplyStanding(!suspended, suspended, "Under review.", _clock.UtcNow);
        FollowTheLadder();
        await RunAsync(automation);

        automation.Status.Should().Be(AutomationStatus.Disabled);
        automation.AttentionReason.Should().Be("Whoever turned this on no longer has permission to run it.");
        Told().Should().ContainSingle().Which.WasDisabled.Should().BeTrue();
        _published.OfType<AutomationDeliveryRequestedIntegrationEvent>().Should().BeEmpty();
    }

    [Fact]
    public async Task One_that_would_not_have_messaged_them_says_nothing()
    {
        Verified(false);

        var forThemselves = Automation(TellThem);
        await RunAsync(forThemselves);
        forThemselves.AttentionReason.Should().BeNull();

        // A condition said no before it got that far, so nothing was refused.
        var heldBack = Automation(TellTheirFollowers);
        heldBack.ReplaceConditions([((AutomationConditionId?)null, "countAbove", "greaterThan", "100", null)]);
        await RunAsync(heldBack);
        heldBack.AttentionReason.Should().BeNull();

        // Trying it out really sends nothing, whoever is trying it.
        var triedOut = Automation(TellTheirFollowers);
        await RunAsync(triedOut, isSimulated: true);
        triedOut.AttentionReason.Should().BeNull();

        Told().Should().BeEmpty();
    }

    /// <summary>
    /// The engine switches an automation off when the person it runs as loses what its trigger asks for. A step
    /// that asks for something else is refused at every run instead, so whoever adds one has to say who is told.
    /// </summary>
    [Fact]
    public void No_other_step_can_be_refused_at_every_run_with_nobody_told()
    {
        var refusable =
            from step in AutomationCatalog.Actions.Values
            where step.RequiredCapability is not null
            from owner in step.AllowedOwners
            where AutomationCatalog.Triggers.Values.Any(trigger =>
                trigger.AllowedOwners.Contains(owner) && trigger.RequiredCapability != step.RequiredCapability)
            select (step.Key, owner);

        refusable.Should().Equal((TellTheirFollowers, AutomationOwnerKind.Creator));
    }

    // ── What was said ───────────────────────────────────────────────────────────────────────

    private IEnumerable<AutomationNeedsAttentionIntegrationEvent> Told() =>
        _published.OfType<AutomationNeedsAttentionIntegrationEvent>();

    private int ToTheirFollowers() => SentTo("follower");

    private int SentTo(string audience) =>
        _published.OfType<AutomationDeliveryRequestedIntegrationEvent>().Count(sent => sent.Audience == audience);

    // ── The creator ─────────────────────────────────────────────────────────────────────────

    private void Verified(bool isVerified)
    {
        _creator.ApplyVerificationStanding(isVerified, isInReview: false, _clock.UtcNow);
        FollowTheLadder();
    }

    /// <summary>What the creator is called, decided from the facts as the platform decides it.</summary>
    private void FollowTheLadder()
    {
        var (earned, served) = CreatorStatusPolicy.Resolve(_creator);
        _creator.ApplyStatus(earned, served, _clock.UtcNow);
    }

    // ── Their automation ────────────────────────────────────────────────────────────────────

    private AutomationDefinition Automation(params string[] steps)
    {
        var automation = AutomationDefinition.Create(
            AutomationOwnerKind.Creator,
            _creator.UserId,
            _creator.DisplayName,
            UserId.From(_creator.UserId),
            "Share my milestones",
            string.Empty,
            AutomationSource.Builder,
            null,
            "creator.milestoneReached",
            "{}",
            activateImmediately: true,
            _clock.UtcNow,
            null);

        automation.ReplaceActions(steps.Select(step => ((AutomationActionId?)null, step, "{}")));

        return automation;
    }

    private async Task RunAsync(AutomationDefinition automation, int times = 1, bool isSimulated = false)
    {
        for (var run = 0; run < times; run++)
        {
            _clock.Advance(TimeSpan.FromDays(1));

            (await _engine.RunOneAsync(
                automation,
                new AutomationTriggerContext
                {
                    TriggerKey = automation.TriggerKey,
                    TriggerEventId = Guid.NewGuid().ToString("N"),
                    ConcernedOwnerIds = [_creator.UserId],
                    Summary = "You reached a milestone.",
                    OccurredAt = _clock.UtcNow
                },
                AutomationRunReason.DomainEvent,
                isSimulated)).Should().NotBeNull("it is on, so it runs");
        }
    }

    private AutomationEngine Engine()
    {
        var creators = Substitute.For<ICreatorProfileRepository>();
        creators.FindByUserAsync(_creator.UserId, Arg.Any<CancellationToken>()).Returns(_creator);

        // Everybody who follows them, on the first page.
        var follows = Substitute.For<ICommunityFollowers>();
        follows.ListFollowerPageAsync(
                FollowTargetType.Member, _creator.UserId, Arg.Is(0), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns([.. Enumerable.Range(0, Followers).Select(_ => Guid.NewGuid())]);

        var publisher = Substitute.For<IIntegrationEventPublisher>();
        publisher.PublishAsync(Arg.Do<IIntegrationEvent>(_published.Add), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var automations = Substitute.For<IAutomationRepository>();
        var options = Options.Create(new AutomationOptions());
        var scopes = new AutomationScopeAuthorityResolver(
            [new SelfOnlyScopeAuthority(), new CreatorAutomationAuthority(creators, follows)]);

        return new AutomationEngine(
            automations,
            Substitute.For<IAutomationRunRepository>(),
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
            _clock,
            options,
            NullLogger<AutomationEngine>.Instance);
    }
}
