using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.Identity;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// The notice a member gets when signing in to their account is paused after repeated wrong
/// passwords (7 Dec 2026).
/// <para>
/// The sign-in screen gives every refusal one answer, so that it says nothing about which addresses
/// are registered or whether a guess was right. This notice is the only place the owner learns what
/// happened, which is why it is Critical in the mandatory category and why its wording is pinned.
/// </para>
/// </summary>
public sealed class SignInPausedNotificationTests
{
    private static readonly DateTimeOffset PausedAt = new(2026, 12, 7, 18, 0, 0, TimeSpan.Zero);

    private static readonly Guid Member = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void The_owner_is_told_how_many_wrong_passwords_and_for_how_long()
    {
        var trigger = Translate(Paused(attempts: 5, minutes: 15)).Should().ContainSingle().Subject;

        trigger.RecipientUserId.Value.Should().Be(Member);
        trigger.Audience.Should().Be("member");
        trigger.EventName.Should().Be(typeof(UserSignInPausedIntegrationEvent).FullName);
        trigger.Values["attempts"].Should().Be("5");
        trigger.Values["duration"].Should().Be("15 minutes");
        trigger.OccurredAt.Should().Be(PausedAt);
    }

    [Fact]
    public void A_one_minute_pause_reads_in_the_singular()
    {
        var trigger = Translate(Paused(attempts: 3, minutes: 1)).Should().ContainSingle().Subject;

        trigger.Values["duration"].Should().Be("1 minute");
    }

    /// <summary>
    /// The subject is the account, so the dispatcher's de-duplication collapses every pause on one
    /// account into the rule's window, rather than one notice per lockout.
    /// </summary>
    [Fact]
    public void The_subject_is_the_account()
    {
        var trigger = Translate(Paused(attempts: 5, minutes: 15)).Should().ContainSingle().Subject;

        trigger.SubjectType.Should().Be("account");
        trigger.SubjectId.Should().Be(Member.ToString());
    }

    /// <summary>
    /// <b>Critical, in the mandatory category, on every channel.</b> The member it is written for is
    /// the one whose password is being guessed and who did not ask for it; dropped to High it would
    /// route and still not reach a member who has turned email off.
    /// </summary>
    [Fact]
    public void The_rule_is_critical_mandatory_and_goes_everywhere()
    {
        var rule = new IdentityNotificationRuleContributor().GetRules()
            .Should().ContainSingle(candidate => candidate.TemplateKey == NotificationTemplateKeys.SignInPaused)
            .Subject;

        rule.EventName.Should().Be(typeof(UserSignInPausedIntegrationEvent).FullName);
        rule.CategoryKey.Should().Be(NotificationCategoryKeys.Security);
        rule.Priority.Should().Be(NotificationPriority.Critical);
        rule.Channels.Should().BeEquivalentTo(new[]
        {
            NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email
        });
    }

    /// <summary>
    /// <b>A day's window.</b> Whoever is guessing can start a new lockout every fifteen minutes;
    /// without a window that is ninety-six emails a day to the member, spent from the quota the
    /// recovery codes share.
    /// </summary>
    [Fact]
    public void The_rule_tells_a_member_at_most_once_a_day()
    {
        var rule = new IdentityNotificationRuleContributor().GetRules()
            .Single(candidate => candidate.TemplateKey == NotificationTemplateKeys.SignInPaused);

        rule.DeduplicationWindow.Should().Be(TimeSpan.FromHours(24));
    }

    [Fact]
    public void The_template_exists_and_asks_only_for_what_the_consumer_supplies()
    {
        var template = new PlatformNotificationTemplateContributor().GetTemplates()
            .Should().ContainSingle(candidate => candidate.Key == NotificationTemplateKeys.SignInPaused)
            .Subject;

        template.CategoryKey.Should().Be(NotificationCategoryKeys.Security);
        template.Priority.Should().Be(NotificationPriority.Critical);
        template.RouteTemplate.Should().Be("/profile/account-security");

        var supplied = Translate(Paused(attempts: 5, minutes: 15)).Single().Values.Keys;
        template.Variables.Select(variable => variable.Name)
            .Should().BeEquivalentTo(supplied, "a declared variable nothing fills renders a hole in the notice");
    }

    /// <summary>
    /// <b>The wording says what to do whether or not it was the member</b>, and names no address and
    /// no device, so it can sit on a lock screen.
    /// </summary>
    [Fact]
    public void The_wording_serves_both_the_member_who_mistyped_and_the_one_being_guessed()
    {
        var english = new PlatformNotificationTemplateContributor().GetTemplates()
            .Single(candidate => candidate.Key == NotificationTemplateKeys.SignInPaused)
            .Localizations.Should().ContainSingle(localization => localization.Language == "en").Subject;

        english.Title.Should().Be("Signing in to your account is paused");
        english.Body.Should().Contain("{attempts} times in a row").And.Contain("paused for {duration}");
        english.Body.Should().Contain("If that was you").And.Contain("If it was not you, change your password now");
        english.Body.Should().Contain("You stay signed in on your devices.");
        english.ShortBody.Should().Be("Signing in is paused for {duration} after {attempts} wrong passwords.");
    }

    private static UserSignInPausedIntegrationEvent Paused(int attempts, int minutes) => new()
    {
        UserId = Member,
        FailedAttempts = attempts,
        PausedAt = PausedAt,
        PausedUntil = PausedAt.AddMinutes(minutes)
    };

    /// <summary>
    /// Runs the event through the consumer's message-bus entry point with a dispatcher that records,
    /// the same way <c>FinancialNotificationTests</c> does.
    /// </summary>
    private static IReadOnlyList<NotificationTrigger> Translate(UserSignInPausedIntegrationEvent integrationEvent)
    {
        var dispatcher = new RecordingDispatcher();

        new UserSignInPausedConsumer(dispatcher)
            .Handle(
                new IntegrationEventNotification<UserSignInPausedIntegrationEvent>(integrationEvent),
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
