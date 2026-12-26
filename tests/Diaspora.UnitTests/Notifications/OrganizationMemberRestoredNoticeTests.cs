using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What somebody is told when an administrator brings them back into an organization — 22 Dec 2026.
/// <para>
/// They made no request, and nobody told them they had been removed. The notice for somebody let in,
/// "Your request was approved", would be about nothing they did.
/// </para>
/// </summary>
public sealed class OrganizationMemberRestoredNoticeTests
{
    [Fact]
    public void Somebody_brought_back_is_not_told_that_a_request_was_approved()
    {
        RuleFor(Joined(wasRestored: true)).TemplateKey
            .Should().Be(NotificationTemplateKeys.OrganizationMembershipRestored);

        RuleFor(Joined(wasApproved: true)).TemplateKey
            .Should().Be(NotificationTemplateKeys.OrganizationMembershipApproved);
    }

    /// <summary>
    /// They created it, joined an open one or accepted an invitation (owner, 24 Dec 2026). They did it
    /// themselves, a moment ago, and nothing was approved.
    /// </summary>
    [Fact]
    public void Somebody_who_let_themselves_in_is_told_nothing() =>
        Triggers(Joined()).Should().BeEmpty();

    /// <summary>
    /// Nobody tells them about the removal, so this may be how they find out. A push would show it on
    /// a locked screen, to whoever is looking.
    /// </summary>
    [Fact]
    public void It_waits_in_the_inbox_and_never_reaches_the_phone()
    {
        RuleFor(Joined(wasRestored: true)).Channels
            .Should().Equal(NotificationChannelKind.InApp);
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
        english.Body.Should().Be("An administrator of {organization} brought you back as {role}.");
        english.Body.Should().NotContain("approved");
    }

    /// <summary>The one rule in the catalogue that answers this event.</summary>
    private static NotificationRuleSeed RuleFor(OrganizationMemberJoinedIntegrationEvent integrationEvent)
    {
        var trigger = Translate(integrationEvent);

        return new CommunityNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject;
    }

    private static OrganizationMemberJoinedIntegrationEvent Joined(
        bool wasRestored = false, bool wasApproved = false) => new()
    {
        MembershipId = Guid.NewGuid(),
        OrganizationId = Guid.NewGuid(),
        MemberUserId = Guid.NewGuid(),
        Role = "Member",
        IsMembershipPublic = false,
        MemberCount = 12,
        JoinedAt = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero),
        WasRestored = wasRestored,
        WasApproved = wasApproved,
        OrganizationName = "Lagos Supper Club"
    };

    private static NotificationTrigger Translate(OrganizationMemberJoinedIntegrationEvent integrationEvent) =>
        Triggers(integrationEvent).Should().ContainSingle().Subject;

    private static IReadOnlyList<NotificationTrigger> Triggers(
        OrganizationMemberJoinedIntegrationEvent integrationEvent)
    {
        var dispatcher = new RecordingDispatcher();

        new OrganizationMemberJoinedConsumer(dispatcher)
            .Handle(
                new IntegrationEventNotification<OrganizationMemberJoinedIntegrationEvent>(integrationEvent),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return dispatcher.Triggers;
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

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
