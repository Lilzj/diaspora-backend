using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.CommunityLife;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What people read when somebody asks to join their organization, when they are declined or invited, and
/// when they are given a bigger role — 22 Dec 2026.
/// <para>
/// Each goes through the consumer, the rule and the template the platform ships with, so a value nothing
/// fills or an audience no rule names fails here. Nothing else would say so: a message with a hole in it
/// is still sent, and one without a rule is not sent at all.
/// </para>
/// </summary>
public sealed class OrganizationNoticeWordsTests
{
    private const string Name = "Lagos Supper Club";

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Id = Guid.NewGuid();
    private static readonly Guid Recipient = Guid.NewGuid();

    private static readonly NotificationChannelKind[] InboxOnly = [NotificationChannelKind.InApp];

    private static readonly NotificationChannelKind[] InboxAndPhone =
        [NotificationChannelKind.InApp, NotificationChannelKind.Push];

    // ── Somebody asks ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_first_request_is_always_told_and_while_somebody_waits_once_a_day()
    {
        var first = Waiting(count: 1, isFirst: true);
        var more = Waiting(count: 3, isFirst: false);

        first.Title.Should().Be("Somebody wants to join");
        first.Body.Should().Be("Lagos Supper Club has a request to answer.");
        first.Phone.Should().Be("An organisation you help to run has a request to answer.");
        first.Route.Should().Be($"/community-life/org/members/{Id}");

        more.Title.Should().Be(first.Title);
        more.Body.Should().Be("Lagos Supper Club has 3 requests to answer.");
        more.Phone.Should().Be(first.Phone);
        more.Route.Should().Be(first.Route);

        first.Rule.Channels.Should().Equal(InboxAndPhone);
        more.Rule.Channels.Should().Equal(InboxAndPhone);

        first.Rule.DeduplicationWindow.Should().Be(TimeSpan.Zero);
        more.Rule.DeduplicationWindow.Should().Be(TimeSpan.FromDays(1));

        // A repeat is looked for by template, so the day is only counted from the first notice while
        // these two agree.
        more.Rule.TemplateKey.Should().Be(first.Rule.TemplateKey);
        more.Rule.Key.Should().NotBe(first.Rule.Key);

        // As with the hour that the phone is quiet for. Nobody chose how soon they hear of a request, so
        // somebody who wants their organizations once a day still gets them once a day.
        more.Stream.Should().Be(first.Stream);
        first.Stream.Should().NotBeNull();
        first.Stream!.HasOwnTiming.Should().BeFalse();
    }

    // ── Somebody is declined ────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_refusal_is_told_in_the_inbox_and_never_on_the_phone()
    {
        var plain = Declined(reason: null);
        var explained = Declined("We are full until March.");

        plain.Title.Should().Be("Your request was declined");
        plain.Body.Should().Be("Lagos Supper Club declined your request to join. You can ask again.");

        explained.Title.Should().Be("Your request was declined");
        explained.Body.Should().Be(
            "Lagos Supper Club declined your request to join. They wrote: “We are full until March”. You can ask again.");

        foreach (var message in new[] { plain, explained })
        {
            message.Rule.Channels.Should().Equal(InboxOnly);
            message.Rule.DeduplicationWindow.Should().Be(TimeSpan.Zero);
            message.Route.Should().Be($"/community-life/org/{Id}");
        }
    }

    /// <summary>The reason is somebody else's text inside our sentence. It is quoted, never read as ours.</summary>
    [Theory]
    [InlineData("Ask {organization} for {reason}", "“Ask {organization} for {reason}”")]
    [InlineData("Come back soon!", "“Come back soon!”")]
    [InlineData("Two things:\nthe form, and the fee.", "“Two things:\nthe form, and the fee”")]
    public void The_reason_is_printed_as_it_was_written(string written, string quoted) =>
        Declined(written).Body.Should().Contain($"They wrote: {quoted}. You can ask again.");

    /// <summary>A reason of nothing but full stops leaves nothing to quote.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ... ")]
    public void A_reason_with_nothing_in_it_is_no_reason(string written) =>
        Declined(written).Body.Should().NotContain("They wrote");

    // ── Somebody is invited ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_invitation_waits_in_the_inbox_and_is_told_once_a_week()
    {
        var message = Invited("Volunteer");

        message.Title.Should().Be("You are invited to join");
        message.Body.Should().Be(
            "Lagos Supper Club has invited you to join as a volunteer. You can accept or decline.");
        message.Route.Should().Be($"/community-life/org/{Id}", "an invitation is answered on the page itself");
        message.Rule.Channels.Should().Equal(InboxOnly);
        message.Rule.DeduplicationWindow.Should().Be(TimeSpan.FromDays(7));
    }

    // ── Somebody has a bigger role ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_new_role_and_a_new_owner_are_two_messages()
    {
        var promoted = Raised("Administrator");
        var owner = Raised("Owner");

        promoted.Title.Should().Be("You have a new role");
        promoted.Body.Should().Be("Lagos Supper Club has made you an administrator.");
        promoted.Phone.Should().Be("An organisation you belong to has given you a new role.");

        owner.Title.Should().Be("An organisation was handed to you");
        owner.Body.Should().Be("You are now the owner of Lagos Supper Club. You can hand it on to somebody else.");
        owner.Phone.Should().Be("You are now its owner.");
        owner.Rule.Priority.Should().Be(NotificationPriority.High);

        promoted.Stream.Should().NotBeNull().And.NotBe(Waiting(count: 1, isFirst: true).Stream);

        foreach (var message in new[] { promoted, owner })
        {
            message.Rule.Channels.Should().Equal(InboxAndPhone);
            message.Rule.DeduplicationWindow.Should().Be(TimeSpan.Zero);
            message.Route.Should().Be($"/community-life/org/{Id}");
        }
    }

    /// <summary>
    /// The roles belong to CommunityLife and the words for them to this module, which sees only a name.
    /// A role added there without words here would reach a member as its identifier.
    /// </summary>
    [Fact]
    public void Every_role_has_words()
    {
        foreach (var role in Enum.GetNames<MembershipRole>())
        {
            Invited(role).Body.Should().MatchRegex(
                "to join as (a|an|the) [a-z]+\\. ", "{0} has to read as a word with its article", role);
        }

        Enum.GetNames<MembershipRole>().Should().Contain("Organizer");
        Invited("Organizer").Body.Should().Contain("as an organiser.", "members read British spelling");
    }

    // ── What a locked phone shows ───────────────────────────────────────────────────────────────

    /// <summary>
    /// That somebody belongs to a mosque, a union or a support group is for them to say, and a title and a
    /// short body are what a phone shows to whoever is holding it. Every notice about an organization, not
    /// only the ones above.
    /// </summary>
    [Fact]
    public void No_notice_about_an_organization_names_it_on_the_phone()
    {
        var templates = Templates()
            .Where(template => template.CategoryKey == NotificationCategoryKeys.Organizations)
            .ToList();

        templates.Should().HaveCountGreaterThan(6, "the sweep has to read the ones above as well");

        foreach (var template in templates)
        {
            foreach (var text in template.Localizations)
            {
                text.ShortBody.Should().NotBeNullOrEmpty(
                    "{0} would show its whole body on the phone, and the body names the organization", template.Key);

                $"{text.Title} {text.ShortBody}".Should().NotContain(
                    "{", "{0} would put a value from the organization on a locked phone", template.Key);
            }
        }
    }

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    private sealed record Message(
        NotificationRuleSeed Rule, string Title, string Body, string? Phone, string? Route, NotificationStream? Stream);

    private static Message Waiting(int count, bool isFirst) => Read(
        dispatcher => new OrganizationRequestWaitingConsumer(dispatcher),
        new OrganizationRequestWaitingIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            WaitingCount = count,
            IsFirst = isFirst,
            RequestedAt = Now
        });

    private static Message Declined(string? reason) => Read(
        dispatcher => new OrganizationRequestDeclinedConsumer(dispatcher),
        new OrganizationRequestDeclinedIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            Reason = reason,
            DeclinedAt = Now
        });

    private static Message Invited(string role) => Read(
        dispatcher => new OrganizationInvitationSentConsumer(dispatcher),
        new OrganizationInvitationSentIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            Role = role,
            InvitedAt = Now
        });

    private static Message Raised(string role) => Read(
        dispatcher => new OrganizationRoleRaisedConsumer(dispatcher),
        new OrganizationRoleRaisedIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            Role = role,
            RaisedAt = Now
        });

    /// <summary>The one message an event sends, as its recipient reads it.</summary>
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

        trigger.RecipientUserId.Value.Should().Be(Recipient);
        trigger.SubjectType.Should().Be("organization");
        trigger.SubjectId.Should().Be(Id.ToString());

        var rule = new CommunityNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject;

        rule.CategoryKey.Should().Be(NotificationCategoryKeys.Organizations);

        var template = Templates().Should().ContainSingle(template => template.Key == rule.TemplateKey).Subject;

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(
                        NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(template, new FakeGuidGenerator(), Now)!,
                Language = "en",
                Values = trigger.Values,
                Count = trigger.Count
            });

        rendered.IsSuccess.Should().BeTrue();

        return new Message(
            rule,
            rendered.Value.Title,
            rendered.Value.Body,
            rendered.Value.ShortBody,
            rendered.Value.Route,
            trigger.Stream);
    }

    private static List<NotificationTemplateSeed> Templates() =>
        [.. new CommunityNotificationTemplateContributor().GetTemplates()];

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
