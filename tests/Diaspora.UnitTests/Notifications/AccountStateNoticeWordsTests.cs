using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Modules.Notifications.Application.Consumers.Identity;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Realtime;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.Modules.Notifications.Realtime;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What a member reads when their account changes state — 24 Dec 2026.
/// <para>
/// The first message about every new account said "Your Diaspora account is now PhoneVerificationPending", in the
/// app, by push and by email. Identity's own name for the state had gone into the sentence as it was.
/// </para>
/// <para>
/// Each goes through the consumer, the rule and the template the platform ships with, because the name got through
/// all three.
/// </para>
/// </summary>
public sealed class AccountStateNoticeWordsTests
{
    private const string Appeal = "If you think this is a mistake, open Diaspora and appeal from the screen you see.";

    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Member = Guid.NewGuid();

    // ── No state by its name ────────────────────────────────────────────────────────────────────

    /// <summary>Asked of Identity's own list, so a state that is added there fails here until it has words.</summary>
    [Fact]
    public void Every_state_has_words_of_its_own()
    {
        var withoutWords = Read("Verified", "NotAStateOfOurs");

        var wordless = AccessState.All
            .Where(state => Read("Verified", state.Name).Phone == withoutWords.Phone)
            .Select(state => state.Name);

        wordless.Should().BeEmpty("a member reads these in a sentence: put them in words in StateOfAccount");
        AccessState.All.Select(state => Read("Verified", state.Name).Phone).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void No_move_an_account_can_make_is_told_by_the_name_of_a_state()
    {
        AccessStateTransitions.All.Should().NotBeEmpty();

        foreach (var (from, to) in AccessStateTransitions.All)
        {
            var message = Read(from.Name, to.Name);

            foreach (var state in AccessState.All)
            {
                $"{message.Title} {message.Body} {message.Phone}".Should()
                    .NotContain(state.Name, "that is what the code calls it ({0} to {1})", from.Name, to.Name);
            }
        }
    }

    /// <summary>Published by a newer Identity than this one knows. The member is told, and not by its name.</summary>
    [Fact]
    public void A_state_without_words_is_still_told()
    {
        Read("Verified", "NotAStateOfOurs").Should().Be(new Message(
            "Your account status changed",
            "Your Diaspora account is now in a different state.",
            "Your account is now in a different state."));
    }

    // ── What each of them says ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("LimitedAccess", "Suspended", "suspended")]
    [InlineData("Verified", "Locked", "locked")]
    [InlineData("Verified", "Disabled", "disabled")]
    [InlineData("VerificationPending", "VerificationUnderReview", "being reviewed for verification")]
    [InlineData("VerificationUnderReview", "Verified", "verified")]
    [InlineData("VerificationUnderReview", "LimitedAccess", "on limited access")]
    public void A_state_is_told_in_words(string from, string to, string words) =>
        Read(from, to).Phone.Should().Be($"Your account is now {words}.");

    /// <summary>
    /// "Now verified" is no news to somebody who was verified before they were suspended. That they are let back in
    /// is.
    /// </summary>
    [Theory]
    [InlineData("Disabled", "LimitedAccess", "on limited access")]
    [InlineData("Suspended", "LimitedAccess", "on limited access")]
    [InlineData("Suspended", "VerificationPending", "waiting to be verified")]
    [InlineData("Suspended", "VerificationUnderReview", "being reviewed for verification")]
    [InlineData("Suspended", "Verified", "verified")]
    [InlineData("Locked", "PhoneVerificationPending", "waiting for you to confirm your phone number")]
    public void An_account_that_is_given_back_is_open_again(string from, string to, string words) =>
        Read(from, to).Phone.Should().Be($"Your account is now open again, and {words}.");

    [Fact]
    public void A_suspension_names_the_state_the_reason_and_the_day_it_ends()
    {
        var message = Read(
            "Verified", "Suspended", "Repeated scam adverts.", new DateTimeOffset(2027, 1, 7, 9, 0, 0, TimeSpan.Zero));

        message.Title.Should().Be("Your account status changed");
        message.Body.Should().Be(
            "Your Diaspora account is now suspended. The reason Diaspora gave: Repeated scam adverts. "
            + $"It ends on 7 Jan 2027. {Appeal}");
    }

    [Fact]
    public void An_account_that_staff_close_names_the_state_and_the_reason()
    {
        Read("LimitedAccess", "Disabled", "This account was made to deceive people.").Body.Should().Be(
            "Your Diaspora account is now disabled. The reason Diaspora gave: This account was made to deceive people. "
            + Appeal);
    }

    [Fact]
    public void An_account_that_is_given_back_names_the_state_and_the_reason()
    {
        Read("Disabled", "LimitedAccess", "We read your appeal and you were right").Body.Should().Be(
            "Your Diaspora account is now open again, and on limited access. "
            + "The reason Diaspora gave: We read your appeal and you were right.");
    }

    // ── What they have just done themselves ─────────────────────────────────────────────────────

    /// <summary>
    /// Nobody needs telling that they have just signed up (owner, 24 Dec 2026). Whatever somebody else decides is
    /// told, and so is a reason that Identity adds, until somebody says that it is the member's own doing.
    /// </summary>
    [Fact]
    public void A_member_is_not_told_what_they_have_just_done_themselves()
    {
        AccessStateChangeReason[] theirOwn =
        [
            AccessStateChangeReason.Registration,
            AccessStateChangeReason.PhoneVerified,
            AccessStateChangeReason.VerificationRequested
        ];

        // An erasure is told to nobody at all: AccountErasureNoticeTests.
        foreach (var reason in Enum.GetValues<AccessStateChangeReason>().Except([AccessStateChangeReason.AccountErased]))
        {
            Moved("LimitedAccess", "VerificationPending", reason, Substitute.For<IRealtimeNotifier>())
                .Should().HaveCount(theirOwn.Contains(reason) ? 0 : 1, "that is who decided {0}", reason);
        }
    }

    /// <summary>The app that is open on their phone asks what they may do now when it hears of a move.</summary>
    [Fact]
    public async Task The_open_app_hears_of_it_all_the_same()
    {
        var realtime = Substitute.For<IRealtimeNotifier>();

        Moved("PhoneVerificationPending", "LimitedAccess", AccessStateChangeReason.PhoneVerified, realtime)
            .Should().BeEmpty();

        await realtime.ReceivedWithAnyArgs(1).SendToUserAsync(default!, default!, default!, default);
    }

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    private sealed record Message(string Title, string Body, string? Phone);

    /// <summary>What the member is told when their account moves, before any of it is put into words.</summary>
    private static List<NotificationTrigger> Moved(
        string from,
        string to,
        AccessStateChangeReason reason,
        IRealtimeNotifier realtime,
        string? note = null,
        DateTimeOffset? until = null)
    {
        var dispatcher = Substitute.For<INotificationDispatcher>();
        var triggers = new List<NotificationTrigger>();

        dispatcher.DispatchAsync(Arg.Do<NotificationTrigger>(triggers.Add), Arg.Any<CancellationToken>());

        new UserAccessStateChangedConsumer(dispatcher, new AccessStateRealtimeRelay(realtime))
            .Handle(
                new IntegrationEventNotification<UserAccessStateChangedIntegrationEvent>(
                    new UserAccessStateChangedIntegrationEvent
                    {
                        UserId = Member,
                        FromState = from,
                        ToState = to,
                        Reason = reason.ToString(),
                        Note = note,
                        Until = until
                    }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return triggers;
    }

    /// <summary>The one message a move sends, as the member reads it.</summary>
    private static Message Read(string from, string to, string? note = null, DateTimeOffset? until = null)
    {
        var trigger = Moved(
                from,
                to,
                AccessStateChangeReason.ModerationReinstatement,
                Substitute.For<IRealtimeNotifier>(),
                note,
                until)
            .Should().ContainSingle().Subject;

        var rule = new IdentityNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule => rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject;

        var template = new PlatformNotificationTemplateContributor().GetTemplates()
            .Should().ContainSingle(template => template.Key == rule.TemplateKey).Subject;

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(
                        NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(template, new FakeGuidGenerator(), Now)!,
                Language = "en",
                Values = trigger.Values
            });

        rendered.IsSuccess.Should().BeTrue();

        return new Message(rendered.Value.Title, rendered.Value.Body.TrimEnd(), rendered.Value.ShortBody);
    }
}
