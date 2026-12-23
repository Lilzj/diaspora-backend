using System.Text.RegularExpressions;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Creator.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.Creator;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Domain.Policies;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What a creator reads about their application to be a verified creator, in the words the owner chose on
/// 23 Dec 2026.
/// <para>
/// Each goes through the consumer, the rule and the template the platform ships with, so a value nothing
/// fills or an audience no rule names fails here. Nothing else would say so.
/// </para>
/// </summary>
public sealed class CreatorVerificationNoticeWordsTests
{
    private const string Written = "Two of your guides copy another site.";

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Application = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();

    // ── The answer ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_approval_says_until_when()
    {
        var message = Approved("Careful, useful guides.");

        message.Title.Should().Be("You are a verified creator");
        message.Body.Should().Be(
            "Your application was approved, and you are a verified creator until 23 Dec 2027. The reviewer wrote: "
            + "“Careful, useful guides”. Your profile now shows the verified badge, which some grants ask for.");
        message.Phone.Should().Be("Your application was approved.");
    }

    [Fact]
    public void A_refusal_says_that_it_can_be_appealed()
    {
        var message = Refused(Written, canAppeal: true);

        message.Title.Should().Be("Your creator application was not approved");
        message.Body.Should().Be(
            "A reviewer did not approve your application to be a verified creator. They wrote: “Two of your guides "
            + "copy another site”. You can appeal once, from your creator verification page.");
        message.Phone.Should().Be("You can appeal once.");
    }

    /// <summary>There is one appeal, so its refusal offers no other.</summary>
    [Fact]
    public void A_refused_appeal_says_that_the_decision_stands()
    {
        var message = AppealRefused(Written);

        message.Title.Should().Be("Your appeal was not successful");
        message.Body.Should().Be(
            "A reviewer looked at your appeal, and your application to be a verified creator is still not approved. "
            + "They wrote: “Two of your guides copy another site”. You cannot appeal again, so this decision stands. "
            + "You can still publish, and your followers stay.");
        message.Phone.Should().Be("You can still publish, and your followers stay.");
    }

    /// <summary>In a later year, for a creator whose one appeal went to an earlier refusal.</summary>
    [Fact]
    public void A_refusal_with_the_appeal_used_does_not_offer_it()
    {
        var message = Refused(Written, canAppeal: false);

        message.Title.Should().Be("Your creator application was not approved");
        message.Body.Should().Be(
            "A reviewer did not approve your application to be a verified creator. They wrote: “Two of your guides "
            + "copy another site”. You have already used your one appeal, so this decision stands. You can still "
            + "publish, and your followers stay.");
        message.Phone.Should().Be("You can still publish, and your followers stay.");
    }

    /// <summary>Published before the fact said whether it can be appealed. A refusal nearly always can.</summary>
    [Fact]
    public void A_refusal_that_does_not_say_is_one_that_can_be_appealed() =>
        Refused(Written, canAppeal: null).Should().Be(Refused(Written, canAppeal: true));

    // ── A reviewer needs more ───────────────────────────────────────────────────────────────────

    [Fact]
    public void A_request_says_what_is_needed_and_by_when()
    {
        var message = Asked(
            new DateTimeOffset(2027, 1, 12, 17, 0, 0, TimeSpan.Zero),
            "One more guide in your own words.",
            "Where the photos come from");

        message.Title.Should().Be("Your creator application needs something more");
        message.Body.Should().Be(
            "A reviewer needs something more before deciding on your application. They asked for: “One more guide in "
            + "your own words” and “Where the photos come from”. Please send your application again by 12 Jan 2027, "
            + "from your creator verification page.");
        message.Phone.Should().Be("Please answer by 12 Jan 2027.");
    }

    [Fact]
    public void A_request_without_a_date_does_not_hurry_anybody()
    {
        var message = Asked(by: null, "One more guide in your own words.");

        message.Title.Should().Be("Your creator application needs something more");
        message.Body.Should().Be(
            "A reviewer needs something more before deciding on your application. They asked for: “One more guide in "
            + "your own words”. When you have it, send your application again from your creator verification page.");
        message.Phone.Should().Be("A reviewer has asked you for something.");
    }

    [Fact]
    public void Everything_asked_for_is_listed() =>
        Asked(by: null, "A guide.", "A photo.", " ", "A link.").Body
            .Should().Contain("They asked for: “A guide”, “A photo” and “A link”. When you have it");

    // ── It is taken away, or it runs out ────────────────────────────────────────────────────────

    /// <summary>It cannot be appealed today, so nothing here says that it can.</summary>
    [Fact]
    public void A_suspension_says_what_is_lost_and_what_is_not()
    {
        var message = Suspended(Written);

        message.Title.Should().Be("Your creator verification is suspended");
        message.Body.Should().Be(
            "We have suspended your creator verification. The reviewer wrote: “Two of your guides copy another site”. "
            + "You are not shown as a verified creator, and you cannot apply again while it is suspended. You can "
            + "still publish, and your followers stay.");
        message.Phone.Should().Be("You can still publish, and your followers stay.");
    }

    [Fact]
    public void An_approval_that_ended_says_when_and_that_they_can_apply_again()
    {
        var message = Decided(CreatorVerificationState.Expired, reason: null, endsAt: Now.AddDays(-1));

        message.Title.Should().Be("Your creator verification has ended");
        message.Body.Should().Be(
            "An approval lasts a year, and yours ended on 22 Dec. You are no longer shown as a verified creator. "
            + "You can apply again now, from your creator verification page.");
        message.Phone.Should().Be("You can apply again now.");
    }

    /// <summary>
    /// Diaspora takes a new application only once the approval has ended. Somebody told to renew before that
    /// would be refused.
    /// </summary>
    [Fact]
    public void Nothing_suggests_applying_again_before_the_approval_has_ended()
    {
        var suggesting = new CreatorNotificationTemplateContributor().GetTemplates()
            .Where(template => template.Localizations.Any(text => Regex.IsMatch(
                $"{text.Title} {text.Body} {text.ShortBody}", "renew|can apply again", RegexOptions.IgnoreCase)))
            .Select(template => template.Key);

        suggesting.Should().Equal(NotificationTemplateKeys.CreatorVerificationEnded);
    }

    // ── What a reviewer wrote ───────────────────────────────────────────────────────────────────

    /// <summary>Every message that quotes a reviewer, given what they wrote.</summary>
    private static readonly Dictionary<string, Func<string?, Message>> Quoting = new()
    {
        ["an approval"] = written => Approved(written),
        ["a refusal"] = written => Refused(written, canAppeal: true),
        ["a refusal with the appeal used"] = written => Refused(written, canAppeal: false),
        ["a refused appeal"] = written => AppealRefused(written),
        ["a suspension"] = written => Suspended(written),
        ["a request"] = written => Asked(by: null, [.. Enumerable.Repeat(written ?? string.Empty, 10)]),
        ["a request with a date"] = written => Asked(Now.AddDays(14), [.. Enumerable.Repeat(written ?? string.Empty, 10)])
    };

    /// <summary>A reviewer does not have to write anything, and full stops alone are nothing to quote.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData(" ... ")]
    public void With_nothing_written_only_the_quote_is_left_out(string? nothing)
    {
        foreach (var (name, message) in Quoting)
        {
            message(nothing).Body.Should().Be(WithoutTheQuote(message(Written).Body), "{0} says the rest", name);
        }
    }

    /// <summary>
    /// A message that is too long loses its end, and the end is where each of these says what the creator can
    /// do. So it is the quote that is shortened. This is as much as a reviewer can send.
    /// </summary>
    [Fact]
    public void However_much_was_written_the_rest_of_the_message_is_there()
    {
        var longest = string.Concat(Enumerable.Repeat("copied ", 571));

        foreach (var (name, message) in Quoting)
        {
            var body = message(longest).Body;

            body.Length.Should().BeLessThanOrEqualTo(NotificationLimits.MaxBodyLength, name);
            body.Should().Contain("copied…”. ", "{0} is cut after a word, and says that there was more", name);
            WithoutTheQuote(body).Should().Be(message(null).Body, "{0} says the rest", name);
        }
    }

    /// <summary>Half an emoji is not text. The database refuses it, and the creator would hear nothing.</summary>
    [Fact]
    public void What_is_cut_is_never_cut_inside_a_character()
    {
        // The two halves of the first emoji are either side of the thousandth character.
        var body = Refused(new string('a', 999) + "😀 and more", canAppeal: true).Body;

        body.Should().Contain("aaa…”. ");
        body.Any(char.IsSurrogate).Should().BeFalse();
    }

    /// <summary>It is somebody else's text inside our sentence. It is quoted, and never read as ours.</summary>
    [Theory]
    [InlineData("Read {reviewertext} by {endsat}", "“Read {reviewertext} by {endsat}”")]
    [InlineData("Is this yours?", "“Is this yours?”")]
    [InlineData("Two things:\nthe photos, and the dates.", "“Two things:\nthe photos, and the dates”")]
    public void What_was_written_is_printed_as_it_was(string written, string quoted) =>
        Refused(written, canAppeal: true).Body.Should().Contain($"They wrote: {quoted}. You can appeal once");

    /// <summary>A title and a short text are what a locked phone shows to whoever is holding it.</summary>
    [Fact]
    public void Nothing_a_reviewer_wrote_is_on_the_phone()
    {
        foreach (var (name, message) in Quoting)
        {
            var sent = message(Written);

            sent.Phone.Should().NotBeNullOrEmpty("{0} would show its whole text on the phone", name);
            $"{sent.Title} {sent.Phone}".Should().NotContain("guides", name);
        }
    }

    private static string WithoutTheQuote(string body) => Regex.Replace(
        body,
        "(The reviewer wrote|They wrote|They asked for): “.*”\\. ",
        string.Empty,
        RegexOptions.Singleline);

    // ── How they are sent ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Somebody has waited for each of these or has to act on it, so it reaches their mailbox as the identity
    /// check's answers do, whether or not they ever switched email on.
    /// </summary>
    [Fact]
    public void Each_is_told_every_time_and_everywhere()
    {
        var rules = new CreatorNotificationRuleContributor().GetRules().ToList();

        rules.Select(rule => rule.TemplateKey).Should().BeEquivalentTo(
            new CreatorNotificationTemplateContributor().GetTemplates().Select(template => template.Key));

        foreach (var rule in rules)
        {
            rule.CategoryKey.Should().Be(NotificationCategoryKeys.Trust, rule.Key);
            rule.Priority.Should().Be(NotificationPriority.High, rule.Key);
            rule.Channels.Should().BeEquivalentTo(
                [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email], rule.Key);
            AccountMail.Covers(rule.Key).Should().BeTrue(rule.Key);

            // One application for good, so any window would take a second request for the first one again.
            rule.DeduplicationWindow.Should().Be(TimeSpan.Zero, rule.Key);
        }
    }

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    private sealed record Message(string Title, string Body, string? Phone);

    private static Message Approved(string? reason) =>
        Decided(CreatorVerificationState.Approved, reason, endsAt: Now.AddDays(365));

    private static Message Refused(string? reason, bool? canAppeal) =>
        Decided(CreatorVerificationState.Rejected, reason, canAppeal: canAppeal);

    private static Message AppealRefused(string? reason) =>
        Decided(CreatorVerificationState.Rejected, reason, from: CreatorVerificationState.AppealPending);

    private static Message Suspended(string? reason) =>
        Decided(CreatorVerificationState.Suspended, reason, from: CreatorVerificationState.Approved);

    /// <summary>The states as the creator module names them, so that one renamed there fails here.</summary>
    private static Message Decided(
        CreatorVerificationState state,
        string? reason,
        CreatorVerificationState from = CreatorVerificationState.UnderReview,
        bool? canAppeal = false,
        DateTimeOffset? endsAt = null) => Read(
        dispatcher => new CreatorVerificationDecidedConsumer(dispatcher),
        new CreatorVerificationDecidedIntegrationEvent
        {
            ApplicationId = Application,
            CreatorId = Guid.NewGuid(),
            MemberUserId = Member,
            PreviousState = from.ToString(),
            CurrentState = state.ToString(),
            Reason = reason,
            DecidedAt = Now,
            CanAppeal = canAppeal,
            ApprovalEndsAt = endsAt
        });

    private static Message Asked(DateTimeOffset? by, params string[] requested) => Read(
        dispatcher => new CreatorVerificationInformationRequestedConsumer(dispatcher),
        new CreatorVerificationInformationRequestedIntegrationEvent
        {
            ApplicationId = Application,
            CreatorId = Guid.NewGuid(),
            MemberUserId = Member,
            Requested = requested,
            RespondBy = by,
            RequestedAt = Now
        });

    /// <summary>The one message a fact sends, as the creator reads it.</summary>
    private static Message Read<TEvent>(
        Func<INotificationDispatcher, ModuleEventConsumer<TEvent>> consumer, TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        var dispatcher = new RecordingDispatcher();

        consumer(dispatcher)
            .Handle(new IntegrationEventNotification<TEvent>(integrationEvent), CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        var trigger = dispatcher.Triggers.Should().ContainSingle().Subject;

        trigger.RecipientUserId.Value.Should().Be(Member);
        trigger.SubjectId.Should().Be(Application.ToString());

        var rule = new CreatorNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject;

        var template = new CreatorNotificationTemplateContributor().GetTemplates()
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
        rendered.Value.Route.Should().Be("/creator/verification");

        return new Message(rendered.Value.Title, rendered.Value.Body, rendered.Value.ShortBody);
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
