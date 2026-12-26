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
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What people read when somebody asks to join their organization, when they are let in, declined or invited,
/// when they are given a bigger role, and when one is handed over — 22 Dec 2026.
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

    // ── Somebody is let in ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void Somebody_let_in_reads_who_decided_it_and_what_they_are_now()
    {
        var approved = Joined("Member", wasRestored: false);
        var restored = Joined("Administrator", wasRestored: true);

        approved.Title.Should().Be("Your request was approved");
        approved.Body.Should().Be("Lagos Supper Club approved your request to join. You are now a member.");
        approved.Phone.Should().Be("An organisation approved your request to join.");
        approved.Rule.Channels.Should().Equal(InboxAndPhone);

        restored.Title.Should().Be("You are a member again");
        restored.Body.Should().Be(
            "An administrator of Lagos Supper Club brought you back as an administrator.");
        restored.Phone.Should().Be("An administrator brought you back into an organisation.");
        restored.Rule.Channels.Should().Equal(InboxOnly);

        approved.Route.Should().Be($"/community-life/org/{Id}");
        restored.Route.Should().Be(approved.Route);
    }

    /// <summary>An event can be read again long after it was written, and the older ones carry no name.</summary>
    [Fact]
    public void Without_a_name_it_is_still_a_sentence()
    {
        Joined("Member", wasRestored: false, name: null).Body.Should().Be(
            "An organisation approved your request to join. You are now a member.");
        Joined("Member", wasRestored: true, name: null).Body.Should().Be(
            "An administrator of an organisation brought you back as a member.");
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
    public void A_bigger_role_is_told_every_time_and_opens_the_organization()
    {
        var promoted = Raised("Administrator");

        promoted.Title.Should().Be("You have a new role");
        promoted.Body.Should().Be("Lagos Supper Club has made you an administrator.");
        promoted.Phone.Should().Be("An organisation you belong to has given you a new role.");
        promoted.Route.Should().Be($"/community-life/org/{Id}");

        promoted.Rule.Channels.Should().Equal(InboxAndPhone);
        promoted.Rule.DeduplicationWindow.Should().Be(TimeSpan.Zero);

        promoted.Stream.Should().NotBeNull().And.NotBe(Waiting(count: 1, isFirst: true).Stream);
    }

    // ── The organization is handed over ─────────────────────────────────────────────────────────

    /// <summary>
    /// The owner may be waiting for this answer before they can leave, and it runs out. So it is mailed as
    /// well, and nothing holds the phone back.
    /// </summary>
    [Fact]
    public void Somebody_asked_to_take_it_over_is_told_everywhere_and_by_when_to_answer()
    {
        var offer = Offered();

        offer.Title.Should().Be("You are asked to take over an organisation");
        offer.Body.Should().Be(
            "The owner of Lagos Supper Club has asked you to take it over. You can accept or decline, "
            + "and the offer runs out on 5 Jan 2027.");
        offer.Phone.Should().Be("Its owner has asked you. You can accept or decline.");
        offer.Route.Should().Be($"/community-life/org/ownership/{Id}", "that is where it is answered");

        offer.Rule.Channels.Should().Equal(
            NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email);
        offer.Rule.Priority.Should().Be(NotificationPriority.High);
        offer.Rule.DeduplicationWindow.Should().Be(TimeSpan.FromDays(1));
        offer.Stream.Should().BeNull();
    }

    [Fact]
    public void The_owner_who_asked_is_told_either_answer_and_where_it_leaves_them()
    {
        var accepted = Answered(accepted: true);
        var declined = Answered(accepted: false);

        accepted.Title.Should().Be("Your organisation has a new owner");
        accepted.Body.Should().Be(
            "The person you asked to take over Lagos Supper Club has accepted. You are now one of its administrators.");
        accepted.Route.Should().Be($"/community-life/org/{Id}");
        accepted.Rule.Channels.Should().Equal(NotificationChannelKind.InApp, NotificationChannelKind.Email);

        declined.Title.Should().Be("Your offer to hand over an organisation was declined");
        declined.Body.Should().Be(
            "The person you asked to take over Lagos Supper Club has declined. You are still its owner, "
            + "and you can ask somebody else.");
        declined.Route.Should().Be(
            $"/community-life/org/ownership/{Id}", "why they said no is there, and so is asking somebody else");
        declined.Rule.Channels.Should().Equal(InboxOnly);

        foreach (var message in new[] { accepted, declined })
        {
            message.Rule.DeduplicationWindow.Should().Be(TimeSpan.Zero);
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

        templates.Should().HaveCountGreaterThan(8, "the sweep has to read the ones above as well");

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

    /// <summary>Somebody brought back, or somebody whose request was approved.</summary>
    private static Message Joined(string role, bool wasRestored, string? name = Name) => Read(
        dispatcher => new OrganizationMemberJoinedConsumer(dispatcher),
        new OrganizationMemberJoinedIntegrationEvent
        {
            MembershipId = Guid.NewGuid(),
            OrganizationId = Id,
            MemberUserId = Recipient,
            Role = role,
            IsMembershipPublic = false,
            MemberCount = 12,
            JoinedAt = Now,
            WasRestored = wasRestored,
            WasApproved = !wasRestored,
            OrganizationName = name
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

    private static Message Offered() => Read(
        dispatcher => new OrganizationOwnershipOfferedConsumer(dispatcher),
        new OrganizationOwnershipOfferedIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            OfferedAt = Now,
            ExpiresAt = Now.AddDays(14)
        });

    private static Message Answered(bool accepted) => Read(
        dispatcher => new OrganizationOwnershipAnsweredConsumer(dispatcher),
        new OrganizationOwnershipAnsweredIntegrationEvent
        {
            OrganizationId = Id,
            OrganizationName = Name,
            RecipientUserId = Recipient,
            Accepted = accepted,
            AnsweredAt = Now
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

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
