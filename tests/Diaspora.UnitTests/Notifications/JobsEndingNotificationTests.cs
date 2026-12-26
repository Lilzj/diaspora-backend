using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.Jobs;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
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
/// What ends a hiring process, and who hears of it — 22 Dec 2026, PR 5a.
/// <para>
/// An interview called off, an application withdrawn, an employer that closed and an offer taken back: each was
/// recorded and announced to nobody. Each now reaches the one person who did not cause it, in words that name the
/// job and no other member; and a reminder that was waiting for a day that will not come is taken back.
/// </para>
/// </summary>
public sealed class JobsEndingNotificationTests
{
    private const string Mauritius = "Indian/Mauritius";

    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    /// <summary>13:30 on Tue 22 Dec in Mauritius.</summary>
    private static readonly DateTimeOffset Appointment = new(2026, 12, 22, 9, 30, 0, TimeSpan.Zero);

    private static readonly Guid Candidate = Guid.NewGuid();
    private static readonly Guid Employer = Guid.NewGuid();
    private static readonly Guid Subject = Guid.NewGuid();

    // ── The interview ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_interview_the_employer_calls_off_tells_the_candidate_and_takes_back_the_reminder()
    {
        var sent = await HandleAsync(dispatcher => new InterviewCancelledConsumer(dispatcher), Interview(byCandidate: false));

        var trigger = sent.Triggers.Should().ContainSingle().Subject;
        trigger.RecipientUserId.Value.Should().Be(Candidate);
        trigger.Audience.Should().Be("candidate");
        sent.CalledOff.Should().Equal((Candidate, "Jobs", "interview", Subject.ToString()));
    }

    [Fact]
    public async Task One_the_candidate_calls_off_tells_the_employer_and_still_takes_back_the_candidates_reminder()
    {
        var sent = await HandleAsync(dispatcher => new InterviewCancelledConsumer(dispatcher), Interview(byCandidate: true));

        var trigger = sent.Triggers.Should().ContainSingle().Subject;
        trigger.RecipientUserId.Value.Should().Be(Employer);
        trigger.Audience.Should().Be("employer");
        sent.CalledOff.Should().Equal((Candidate, "Jobs", "interview", Subject.ToString()));
    }

    [Fact]
    public async Task One_whose_time_has_passed_tells_nobody()
    {
        var late = Interview(byCandidate: false) with { ScheduledAt = Now.AddHours(-1) };

        (await HandleAsync(dispatcher => new InterviewCancelledConsumer(dispatcher), late)).Triggers.Should().BeEmpty();
    }

    // ── The application ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whether a candidate is told that they were turned down is a decision about the product nobody has made. This
    /// is the test that fails when somebody makes it by accident.
    /// </summary>
    [Theory]
    [InlineData("Rejected")]
    [InlineData("UnderReview")]
    [InlineData("InterviewCompleted")]
    public async Task An_ordinary_decision_still_sends_the_candidate_nothing(string status)
    {
        var sent = await HandleAsync(
            dispatcher => new ApplicationStatusChangedConsumer(dispatcher), Moved(status, employerClosed: false));

        sent.Triggers.Should().BeEmpty();
    }

    [Fact]
    public async Task One_that_ends_because_the_employer_closed_tells_the_candidate()
    {
        var sent = await HandleAsync(
            dispatcher => new ApplicationStatusChangedConsumer(dispatcher), Moved("Rejected", employerClosed: true));

        sent.Triggers.Should().ContainSingle().Which.RecipientUserId.Value.Should().Be(Candidate);
    }

    [Fact]
    public async Task One_the_candidate_withdraws_tells_the_employer()
    {
        var sent = await HandleAsync(
            dispatcher => new ApplicationWithdrawnConsumer(dispatcher), Withdrawn(jobTitle: "Night nurse"));

        sent.Triggers.Should().ContainSingle().Which.RecipientUserId.Value.Should().Be(Employer);

        (await HandleAsync(dispatcher => new ApplicationWithdrawnConsumer(dispatcher), Withdrawn(jobTitle: null)))
            .Triggers.Should().BeEmpty("one published before the contract named the job cannot say which it was");
    }

    // ── The offer ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_offer_taken_back_tells_the_candidate_who_could_still_have_accepted_it()
    {
        var sent = await HandleAsync(dispatcher => new OfferAnsweredConsumer(dispatcher), Offer("Withdrawn", wasOpen: true));

        sent.Triggers.Should().ContainSingle().Which.RecipientUserId.Value.Should().Be(Candidate);
        sent.CalledOff.Should().Equal((Candidate, "Jobs", "offer", Subject.ToString()));
    }

    /// <summary>
    /// A draft was never theirs and a lapsed one no longer is; the other endings they chose. The reminder to answer
    /// goes for all of them: it was sent to people who had accepted.
    /// </summary>
    [Theory]
    [InlineData("Withdrawn", false)]
    [InlineData("Accepted", true)]
    [InlineData("Rejected", true)]
    [InlineData("Expired", false)]
    public async Task Any_other_ending_sends_nothing_and_takes_back_the_reminder_to_answer(string status, bool wasOpen)
    {
        var sent = await HandleAsync(dispatcher => new OfferAnsweredConsumer(dispatcher), Offer(status, wasOpen));

        sent.Triggers.Should().BeEmpty();
        sent.CalledOff.Should().ContainSingle();
    }

    // ── The words ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(
        "jobs.interview.cancelled",
        "Interview cancelled",
        "Your interview for Night nurse on Tue 22 Dec · 13:30, your local time, has been cancelled. You do not need to attend.",
        "Your interview for Night nurse on Tue 22 Dec · 13:30 has been cancelled.",
        "/job/applications")]
    [InlineData(
        "jobs.interview.cancelled.by-candidate",
        "Interview cancelled",
        "A candidate for Night nurse has cancelled their interview on Tue 22 Dec · 13:30, your local time.",
        "A candidate for Night nurse has cancelled their interview on Tue 22 Dec · 13:30.",
        "/job/hiring")]
    [InlineData(
        "jobs.application.withdrawn",
        "Application withdrawn",
        "A candidate has withdrawn their application for Night nurse.",
        "A candidate has withdrawn their application for Night nurse.",
        "/job/hiring")]
    [InlineData(
        "jobs.application.employer-closed",
        "Your application has ended",
        "The employer behind Night nurse has closed their account, so nobody can answer your application. "
            + "It was not a decision about you.",
        "The employer behind Night nurse has closed their account.",
        "/job/applications")]
    [InlineData(
        "jobs.offer.withdrawn",
        "Offer withdrawn",
        "The offer for Night nurse has been withdrawn, so you can no longer accept it.",
        "The offer for Night nurse has been withdrawn.",
        "/job/applications")]
    public void Each_says_what_ended_in_plain_words_and_opens_the_readers_own_list(
        string key, string title, string body, string shortBody, string route)
    {
        var seed = new JobsNotificationTemplateContributor().GetTemplates().Single(template => template.Key == key);

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(seed, new FakeGuidGenerator(), Now)!,
                Language = "en",
                TimeZoneId = Mauritius,
                Values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["jobTitle"] = "Night nurse", ["scheduledAt"] = Appointment
                }
            });

        rendered.IsSuccess.Should().BeTrue();
        rendered.Value.Title.Should().Be(title);
        rendered.Value.Body.Should().Be(body);
        rendered.Value.ShortBody.Should().Be(shortBody);
        rendered.Value.Route.Should().Be(route);
    }

    /// <summary>A rule for an audience no consumer names, or the other way round, is silence that nothing reports.</summary>
    [Fact]
    public async Task Every_one_of_them_has_a_rule_and_the_rule_has_words()
    {
        var sent = new[]
        {
            await HandleAsync(dispatcher => new InterviewCancelledConsumer(dispatcher), Interview(byCandidate: false)),
            await HandleAsync(dispatcher => new InterviewCancelledConsumer(dispatcher), Interview(byCandidate: true)),
            await HandleAsync(dispatcher => new ApplicationWithdrawnConsumer(dispatcher), Withdrawn("Night nurse")),
            await HandleAsync(dispatcher => new ApplicationStatusChangedConsumer(dispatcher), Moved("Rejected", employerClosed: true)),
            await HandleAsync(dispatcher => new OfferAnsweredConsumer(dispatcher), Offer("Withdrawn", wasOpen: true)),
        };

        var rules = new JobsNotificationRuleContributor().GetRules().ToList();
        var templates = new JobsNotificationTemplateContributor().GetTemplates().Select(template => template.Key).ToList();

        foreach (var trigger in sent.SelectMany(one => one.Triggers))
        {
            rules.Should().ContainSingle(rule => rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
                .Which.TemplateKey.Should().Match(key => templates.Contains(key));
        }
    }

    // ── What was waiting ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A reminder is written when its event happens and waits for its moment. Taken back, it is sent on no channel
    /// and nobody sees it; what had already been delivered is the member's, and nothing brings it back out.
    /// </summary>
    [Fact]
    public void A_message_taken_back_before_its_moment_is_sent_on_no_channel()
    {
        var reminder = Notification.Create(
            NotificationId.From(Guid.NewGuid()),
            UserId.From(Candidate),
            "jobs",
            NotificationPriority.Critical,
            "jobs.interview.reminder.v2",
            "jobs.interview.reminder",
            NotificationSource.Create("Jobs", "event", "interview", Subject.ToString()),
            NotificationContent.Create("Interview tomorrow at 13:30", "A reminder.", "en"),
            primaryLink: null,
            Now,
            expiresAt: null,
            groupKey: null,
            isScheduled: true).Value;

        reminder.Queue(Guid.NewGuid(), NotificationChannelKind.InApp, Appointment.AddHours(-24), Now);
        reminder.Queue(Guid.NewGuid(), NotificationChannelKind.Push, Appointment.AddHours(-24), Now);

        reminder.CallOff(SuppressionReasons.CalledOff, Now.AddHours(1)).IsSuccess.Should().BeTrue();

        reminder.Deliveries.Should().OnlyContain(delivery =>
            delivery.Status == DeliveryStatus.Suppressed && delivery.ReasonCode == "CalledOff" && delivery.NextAttemptAt == null);
        reminder.IsLive.Should().BeFalse();
        reminder.IsDeleted.Should().BeTrue();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static InterviewCancelledIntegrationEvent Interview(bool byCandidate) => new()
    {
        InterviewId = Subject,
        ApplicationId = Guid.NewGuid(),
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        CandidateId = Guid.NewGuid(),
        JobTitle = "Night nurse",
        ScheduledAt = Appointment,
        CancelledByCandidate = byCandidate,
        CancelledAt = Now,
        CandidateUserId = Candidate,
        EmployerUserId = Employer
    };

    private static ApplicationStatusChangedIntegrationEvent Moved(string status, bool employerClosed) => new()
    {
        ApplicationId = Subject,
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        CandidateId = Guid.NewGuid(),
        PreviousStatus = "Submitted",
        CurrentStatus = status,
        Reason = "Not this time.",
        IsFirstEmployerResponse = true,
        EmployerClosed = employerClosed,
        JobTitle = "Night nurse",
        ChangedAt = Now,
        CandidateUserId = Candidate,
        EmployerUserId = Employer
    };

    private static ApplicationWithdrawnIntegrationEvent Withdrawn(string? jobTitle) => new()
    {
        ApplicationId = Subject,
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        CandidateId = Guid.NewGuid(),
        PreviousStatus = "Shortlisted",
        JobTitle = jobTitle,
        WithdrawnAt = Now,
        CandidateUserId = Candidate,
        EmployerUserId = Employer
    };

    private static OfferAnsweredIntegrationEvent Offer(string status, bool wasOpen) => new()
    {
        OfferId = Subject,
        ApplicationId = Guid.NewGuid(),
        JobId = Guid.NewGuid(),
        EmployerId = Guid.NewGuid(),
        CandidateId = Guid.NewGuid(),
        Status = status,
        JobTitle = "Night nurse",
        WasOpen = wasOpen,
        AnsweredAt = Now,
        CandidateUserId = Candidate,
        EmployerUserId = Employer
    };

    /// <summary>Driven through the message-bus entry point, so what a consumer translated and never sent fails here.</summary>
    private static async Task<RecordingDispatcher> HandleAsync<TEvent>(
        Func<INotificationDispatcher, ModuleEventConsumer<TEvent>> build, TEvent integrationEvent)
        where TEvent : IIntegrationEvent
    {
        var dispatcher = new RecordingDispatcher();

        await build(dispatcher).Handle(new IntegrationEventNotification<TEvent>(integrationEvent), CancellationToken.None);

        return dispatcher;
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        public List<NotificationTrigger> Triggers { get; } = [];

        public List<(Guid Recipient, string Module, string SubjectType, string SubjectId)> CalledOff { get; } = [];

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            Triggers.Add(trigger);

            return Task.FromResult(Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default)
        {
            CalledOff.Add((recipientUserId.Value, sourceModule, subjectType, subjectId));

            return Task.CompletedTask;
        }
    }
}
