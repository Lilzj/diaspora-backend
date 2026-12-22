using System.Reflection;
using System.Text.RegularExpressions;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Contracts.Events;
using Diaspora.Modules.Automation.Application.Consumers;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Extensibility.Scopes;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// Who is told when the platform switches an automation off, and in what words — 22 Dec 2026. The fact
/// had been published since the engine was written and nothing read it.
/// </summary>
public sealed partial class AutomationStoppedNoticeTests
{
    private const string Reason = "Whoever turned this on no longer has permission to run it.";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly IAutomationRepository _automations = Substitute.For<IAutomationRepository>();
    private readonly IAutomationScopeAuthority _community = Substitute.For<IAutomationScopeAuthority>();
    private readonly List<AutomationDeliveryRequestedIntegrationEvent> _requested = [];

    public AutomationStoppedNoticeTests() =>
        _community.Handles.Returns([AutomationOwnerKind.Community]);

    [Fact]
    public async Task Everybody_who_runs_the_community_now_is_asked_for_once()
    {
        var automation = Stopped(AutomationOwnerKind.Community, Guid.NewGuid());
        UserId[] people = [UserId.New(), UserId.New()];
        RunBy(automation, people);

        var stop = await TellAsync(automation);

        _requested.Select(request => request.RecipientUserId)
            .Should().Equal(people.Select(person => person.Value));

        _requested.Should().OnlyContain(request =>
            request.Audience == AutomationNotificationKeys.StoppedAudience
            && request.AutomationId == automation.Id.Value
            && request.AutomationName == "Welcome new members"
            && request.ScopeName == "Ewe Association"
            && request.Summary == Reason);

        // The stop is the subject, so a fact delivered twice is one message to each of them; and there is
        // no run behind it to settle.
        _requested.Should().OnlyContain(request =>
            request.ActionId == stop.EventId
            && request.RunId == Guid.Empty
            && !request.RequiresSettlementReceipt);
    }

    [Fact]
    public async Task Somebodys_own_is_told_to_them_as_theirs()
    {
        var member = UserId.New();

        await TellAsync(Stopped(AutomationOwnerKind.User, member.Value));

        var request = _requested.Should().ContainSingle().Subject;
        request.RecipientUserId.Should().Be(member.Value);
        request.Audience.Should().Be(AutomationNotificationKeys.OwnStoppedAudience);
        request.ScopeName.Should().BeNull("nobody runs a member's own but them");
    }

    [Fact]
    public async Task Nobody_is_told_about_one_somebody_has_already_turned_back_on()
    {
        var automation = Stopped(AutomationOwnerKind.Community, Guid.NewGuid());
        RunBy(automation, UserId.New());
        automation.TransitionTo(AutomationStatus.Active, UserId.New(), "Ewe Association", Now)
            .Should().BeTrue();

        await TellAsync(automation);

        _requested.Should().BeEmpty();
    }

    [Fact]
    public async Task Nobody_is_told_about_one_that_has_been_deleted()
    {
        var automation = Stopped(AutomationOwnerKind.Community, Guid.NewGuid());
        RunBy(automation, UserId.New());

        await TellAsync(automation, found: false);

        _requested.Should().BeEmpty();
    }

    [Fact]
    public async Task A_community_nobody_runs_has_nobody_to_tell()
    {
        var automation = Stopped(AutomationOwnerKind.Community, Guid.NewGuid());
        RunBy(automation);

        await TellAsync(automation);

        _requested.Should().BeEmpty();
    }

    /// <summary>
    /// Every audience the module can name reaches a rule, a template that exists, and words whose every
    /// blank is declared. A request for an audience without a rule is dropped without an error.
    /// </summary>
    [Fact]
    public void Every_audience_has_a_rule_and_words_that_can_be_filled_in()
    {
        var audiences = typeof(AutomationNotificationKeys)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.Name.EndsWith("Audience", StringComparison.Ordinal))
            .Select(field => (string) field.GetValue(null)!)
            .ToList();

        audiences.Should().Contain(["stopped", "own-stopped", "community"]);

        var rules = new AutomationNotificationRuleContributor().GetRules().ToList();
        var templates = new AutomationNotificationTemplateContributor().GetTemplates()
            .ToDictionary(template => template.Key);

        rules.Select(rule => rule.Audience).Should().BeEquivalentTo(audiences);

        foreach (var rule in rules)
        {
            var template = templates.Should().ContainKey(rule.TemplateKey).WhoseValue;
            var declared = template.Variables.Select(variable => variable.Name);

            string?[] words =
            [
                template.RouteTemplate,
                .. template.Localizations.SelectMany(words => new[] { words.Title, words.Body, words.ShortBody }),
                .. template.Actions.Select(action => action.RouteTemplate)
            ];

            words.OfType<string>().SelectMany(text => Blank().Matches(text)).Select(blank => blank.Groups[1].Value)
                .Should().BeSubsetOf(declared, "{0} would send its blanks as they are", template.Key);
        }
    }

    [GeneratedRegex(@"\{(\w+)\}")]
    private static partial Regex Blank();

    private void RunBy(AutomationDefinition automation, params UserId[] people) =>
        _community.ListAdministratorsAsync(
                automation.OwnerKind, automation.OwnerId, Arg.Any<CancellationToken>())
            .Returns(people);

    private async Task<AutomationNeedsAttentionIntegrationEvent> TellAsync(
        AutomationDefinition automation, bool found = true)
    {
        _automations.GetAsync(automation.Id, Arg.Any<CancellationToken>())
            .Returns(found ? automation : null);

        var publisher = Substitute.For<IIntegrationEventPublisher>();
        await publisher.PublishAsync(
            Arg.Do<IIntegrationEvent>(published =>
                _requested.Add((AutomationDeliveryRequestedIntegrationEvent) published)),
            Arg.Any<CancellationToken>());

        var stop = new AutomationNeedsAttentionIntegrationEvent
        {
            AutomationId = automation.Id.Value,
            OwnerId = automation.OwnerId,
            OwnerKind = automation.OwnerKind.ToString(),
            AutomationName = automation.Name,
            Reason = Reason,
            WasDisabled = true
        };

        await new AutomationNeedsAttentionConsumer(
                _automations,
                new AutomationScopeAuthorityResolver([_community, new SelfOnlyScopeAuthority()]),
                publisher,
                NullLogger<AutomationNeedsAttentionConsumer>.Instance)
            .Handle(
                new IntegrationEventNotification<AutomationNeedsAttentionIntegrationEvent>(stop),
                CancellationToken.None);

        return stop;
    }

    private static AutomationDefinition Stopped(AutomationOwnerKind owner, Guid ownerId)
    {
        var automation = AutomationDefinition.Create(
            owner,
            ownerId,
            "Ewe Association",
            UserId.New(),
            "Welcome new members",
            string.Empty,
            AutomationSource.Builder,
            null,
            "manual.run",
            "{}",
            activateImmediately: true,
            Now,
            null);

        automation.FlagForAttention(Reason, disable: true, Now);
        return automation;
    }
}
