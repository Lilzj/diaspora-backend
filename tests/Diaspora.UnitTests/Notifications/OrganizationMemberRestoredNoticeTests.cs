using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What somebody is told when an administrator brings them back into an organization — 22 Dec 2026.
/// <para>
/// They made no request, and nobody told them they had been removed. The notice for somebody let in,
/// "Your membership has been approved", would have been about nothing they did.
/// </para>
/// </summary>
public sealed class OrganizationMemberRestoredNoticeTests
{
    [Fact]
    public void Somebody_brought_back_is_not_told_that_a_request_was_approved()
    {
        TemplateFor(Joined(wasRestored: true))
            .Should().Be(NotificationTemplateKeys.OrganizationMembershipRestored);

        TemplateFor(Joined(wasRestored: false))
            .Should().Be(NotificationTemplateKeys.OrganizationMembershipApproved);
    }

    [Fact]
    public void The_notice_says_who_acted_and_opens_the_organization()
    {
        var template = new CommunityNotificationTemplateContributor().GetTemplates()
            .Single(candidate => candidate.Key == NotificationTemplateKeys.OrganizationMembershipRestored);

        template.RouteTemplate.Should().Be("/community-life/org/{organizationid}");
        template.Variables.Select(variable => variable.Name).Should().BeSubsetOf(
            Translate(Joined(wasRestored: true)).Values.Keys.Select(key => key.ToLowerInvariant()),
            "a variable nothing fills leaves a hole in the notice");

        var english = template.Localizations.Should()
            .ContainSingle(localization => localization.Language == "en").Subject;

        english.Title.Should().Be("You are a member again");
        english.Body.Should().Contain("An administrator brought you back").And.Contain("{role}");
        english.Body.Should().NotContain("approved");
    }

    /// <summary>The one template the catalogue's rules send for this event.</summary>
    private static string TemplateFor(OrganizationMemberJoinedIntegrationEvent integrationEvent)
    {
        var trigger = Translate(integrationEvent);

        return new CommunityNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject.TemplateKey;
    }

    private static OrganizationMemberJoinedIntegrationEvent Joined(bool wasRestored) => new()
    {
        MembershipId = Guid.NewGuid(),
        OrganizationId = Guid.NewGuid(),
        MemberUserId = Guid.NewGuid(),
        Role = "Member",
        IsMembershipPublic = false,
        MemberCount = 12,
        JoinedAt = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero),
        WasRestored = wasRestored
    };

    private static NotificationTrigger Translate(OrganizationMemberJoinedIntegrationEvent integrationEvent)
    {
        var dispatcher = new RecordingDispatcher();

        new OrganizationMemberJoinedConsumer(dispatcher)
            .Handle(
                new IntegrationEventNotification<OrganizationMemberJoinedIntegrationEvent>(integrationEvent),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return dispatcher.Triggers.Should().ContainSingle().Subject;
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        private readonly List<NotificationTrigger> _triggers = [];

        public IReadOnlyList<NotificationTrigger> Triggers => _triggers;

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(trigger);

            _triggers.Add(trigger);

            return Task.FromResult(
                Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }
    }
}
