using System.Diagnostics.Metrics;
using System.Net.Http.Json;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Automation.Infrastructure.Hosting;
using Diaspora.Modules.Automation.Observability;
using Diaspora.Modules.Automation.Options;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What the sweep does with everything whose time has come: scheduled automations, notices about a date, and the
/// reminders that members set (24 Dec 2026). <b>One that fails does not hold up the others.</b>
/// <para>
/// What fails here fails for real: the database is told to refuse one chosen row, and nothing of the platform is
/// replaced. Requests come first and the clock is moved after them, because a token is checked against the real time.
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class AutomationSweepTests : IdentityTestCore<EmailRecordingWebApplicationFactory>
{
    private const string Automations = "/api/v1/automations";

    private const string ViewingSoon = "housing.viewingReminder";

    private const string JobClosing = "job.closingSoon";

    private int _refusals;

    public AutomationSweepTests(EmailRecordingWebApplicationFactory factory) : base(factory) =>
        ForgetWhatIsWaitingAsync().GetAwaiter().GetResult();

    private AutomationOptions Options => Factory.Services.GetRequiredService<IOptions<AutomationOptions>>().Value;

    // ── Notices about a date ────────────────────────────────────────────────────────────────

    /// <summary>The one that failed is counted, and waits for the next sweep.</summary>
    [Fact]
    public async Task A_notice_that_fails_holds_up_neither_the_others_nor_the_reminders_after_them()
    {
        var first = await WatchAsync(ViewingSoon);
        var second = await WatchAsync(ViewingSoon);
        var viewing = DateTimeOffset.UtcNow.AddDays(2);
        var firstViewing = await AgreeViewingAsync(first.Member, viewing);
        var secondViewing = await AgreeViewingAsync(second.Member, viewing.AddMinutes(1));

        var (reminded, reminder) = await AskForReminderAsync(viewing.AddDays(-1).AddMinutes(30));

        await RefuseRunsOfAsync(first);
        await MoveToAsync(secondViewing);
        await SweepAsync();

        using var _ = new AssertionScope();

        (await TimesToldAsync(second)).Should().Be(1);
        (await NoticeAsync(secondViewing)).Status.Should().Be(AutomationOccurrenceStatus.Completed);
        (await TimesRemindedAsync(reminded)).Should().Be(1);
        (await ReminderAsync(reminder)).State.Should().Be(AutomationReminderState.Sent);

        (await TimesToldAsync(first)).Should().Be(0);
        var waiting = await NoticeAsync(firstViewing);
        waiting.Status.Should().Be(AutomationOccurrenceStatus.Pending, "the next sweep tries it again");
        waiting.Attempts.Should().Be(1);
    }

    /// <summary>
    /// Everybody who watches the same thing is told in one go, the oldest rule first. The rules after the one that
    /// fails have their turn at the first sweep, and it does not cost them a second message at the later ones.
    /// </summary>
    [Fact]
    public async Task A_rule_that_keeps_failing_is_given_up_and_the_others_are_told_once()
    {
        var oldest = await WatchAsync(JobClosing);
        var newer = await WatchAsync(JobClosing);
        var newest = await WatchAsync(JobClosing);
        var job = await PublishJobAsync(DateTimeOffset.UtcNow.AddDays(2));

        await RefuseRunsOfAsync(oldest);
        await MoveToAsync(job);

        using var figures = new Figures(AutomationTelemetry.Tags.Work.Horizon);
        var most = Options.MaximumOccurrenceAttempts;

        for (var attempt = 1; attempt <= most; attempt++)
        {
            await SweepAsync();

            using var _ = new AssertionScope($"attempt {attempt}");
            var notice = await NoticeAsync(job);
            notice.Attempts.Should().Be(attempt);
            notice.Status.Should().Be(
                attempt < most ? AutomationOccurrenceStatus.Pending : AutomationOccurrenceStatus.DeadLettered);

            (await TimesToldAsync(newer)).Should().Be(1);
            (await TimesToldAsync(newest)).Should().Be(1);
        }

        await SweepAsync();

        using var last = new AssertionScope();
        (await NoticeAsync(job)).Attempts.Should().Be(most, "nobody tries it again once it is given up");
        (await TimesToldAsync(oldest)).Should().Be(0);
        (await TimesToldAsync(newer)).Should().Be(1);
        figures.Of("diaspora.automation.retries").Should().Be(most - 1);
        figures.Of("diaspora.automation.dead_letters").Should().Be(1);
    }

    [Fact]
    public async Task What_failed_goes_out_at_the_next_sweep_and_nobody_is_told_twice()
    {
        var older = await WatchAsync(JobClosing);
        var newer = await WatchAsync(JobClosing);
        var job = await PublishJobAsync(DateTimeOffset.UtcNow.AddDays(2));

        await RefuseRunsOfAsync(older);
        await MoveToAsync(job);
        await SweepAsync();
        (await TimesToldAsync(older)).Should().Be(0);

        await RefuseNothingAsync();
        await SweepAsync();
        await SweepAsync();

        using var _ = new AssertionScope();
        (await TimesToldAsync(older)).Should().Be(1);
        (await TimesToldAsync(newer)).Should().Be(1);
        (await RunsOfAsync(newer)).Should().ContainSingle();

        var notice = await NoticeAsync(job);
        notice.Status.Should().Be(AutomationOccurrenceStatus.Completed);
        notice.Attempts.Should().Be(2);
    }

    /// <summary>Nothing can be kept about it, so not even the attempt is counted. Its turn comes again.</summary>
    [Fact]
    public async Task One_that_cannot_even_be_counted_does_not_hold_up_the_others()
    {
        var first = await WatchAsync(ViewingSoon);
        var second = await WatchAsync(ViewingSoon);
        var viewing = DateTimeOffset.UtcNow.AddDays(2);
        var firstViewing = await AgreeViewingAsync(first.Member, viewing);
        var secondViewing = await AgreeViewingAsync(second.Member, viewing.AddMinutes(1));

        await RefuseAsync<AutomationSubjectHorizon>("UPDATE", "Id", (await NoticeAsync(firstViewing)).Id.Value);
        await MoveToAsync(secondViewing);
        await SweepAsync();
        (await TimesToldAsync(first)).Should().Be(0);
        (await TimesToldAsync(second)).Should().Be(1);

        await RefuseNothingAsync();
        await SweepAsync();

        (await TimesToldAsync(first)).Should().Be(1);
        (await TimesToldAsync(second)).Should().Be(1);
    }

    [Fact]
    public async Task A_notice_about_what_is_over_is_not_sent()
    {
        using var figures = new Figures(AutomationTelemetry.Tags.Work.Horizon);
        var watcher = await WatchAsync(ViewingSoon);
        var starts = DateTimeOffset.UtcNow.AddDays(2);
        var viewing = await AgreeViewingAsync(watcher.Member, starts);

        Factory.Clock.MoveTo(starts.AddMinutes(1));
        await SweepAsync();

        (await NoticeAsync(viewing)).Status.Should().Be(AutomationOccurrenceStatus.Skipped);
        (await TimesToldAsync(watcher)).Should().Be(0);
        figures.Of("diaspora.automation.missed").Should().Be(1);
    }

    /// <summary>It was too late to keep the message back, and not to leave the notice as it was put.</summary>
    [Fact]
    public async Task What_is_called_off_while_it_goes_out_stays_called_off()
    {
        var watcher = await WatchAsync(ViewingSoon);
        var viewing = await AgreeViewingAsync(watcher.Member, DateTimeOffset.UtcNow.AddDays(2));
        var daily = await ScheduleDailyAsync(DateTimeOffset.UtcNow.AddHours(2));

        await CallOffWhileItRunsAsync<AutomationSubjectHorizon>(watcher, (await NoticeAsync(viewing)).Id.Value);
        await CallOffWhileItRunsAsync<AutomationOccurrence>(daily, (await OccurrencesOfAsync(daily)).Single().Id.Value);

        Factory.Clock.MoveTo((await OccurrencesOfAsync(daily)).Single().DueAt.AddMinutes(1));
        await SweepAsync();
        await MoveToAsync(viewing);
        await SweepAsync();
        await SweepAsync();

        using var _ = new AssertionScope();
        (await NoticeAsync(viewing)).Status.Should().Be(AutomationOccurrenceStatus.Cancelled);
        (await OccurrencesOfAsync(daily)).Should().ContainSingle()
            .Which.Status.Should().Be(AutomationOccurrenceStatus.Cancelled);
        (await TimesToldAsync(watcher)).Should().Be(1);
        (await TimesToldAsync(daily)).Should().Be(1);
    }

    // ── Scheduled automations ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_scheduled_run_that_fails_does_not_hold_up_the_others_and_is_tried_again()
    {
        var soon = DateTimeOffset.UtcNow.AddHours(2);
        var first = await ScheduleDailyAsync(soon);
        var second = await ScheduleDailyAsync(soon.AddMinutes(1));

        var due = (await OccurrencesOfAsync(second)).Should().ContainSingle().Subject.DueAt;

        await RefuseRunsOfAsync(first);
        Factory.Clock.MoveTo(due.AddMinutes(1));
        await SweepAsync();

        using (new AssertionScope("one of the two failed"))
        {
            (await TimesToldAsync(first)).Should().Be(0);
            var waiting = (await OccurrencesOfAsync(first)).Should().ContainSingle().Subject;
            waiting.Status.Should().Be(AutomationOccurrenceStatus.Pending, "the next sweep tries it again");
            waiting.Attempts.Should().Be(1);

            (await TimesToldAsync(second)).Should().Be(1);
            await ShouldGoOnTomorrowAsync(second, AutomationOccurrenceStatus.Completed);
        }

        await RefuseNothingAsync();
        await SweepAsync();
        await SweepAsync();

        using var _ = new AssertionScope("then it could go out");
        (await TimesToldAsync(first)).Should().Be(1);
        (await TimesToldAsync(second)).Should().Be(1);
        await ShouldGoOnTomorrowAsync(first, AutomationOccurrenceStatus.Completed);
    }

    [Fact]
    public async Task A_schedule_goes_on_after_a_moment_that_was_given_up()
    {
        using var figures = new Figures(AutomationTelemetry.Tags.Work.Occurrence);
        var daily = await ScheduleDailyAsync(DateTimeOffset.UtcNow.AddHours(2));
        var due = (await OccurrencesOfAsync(daily)).Should().ContainSingle().Subject.DueAt;

        await RefuseRunsOfAsync(daily);
        Factory.Clock.MoveTo(due.AddMinutes(1));

        for (var attempt = 1; attempt <= Options.MaximumOccurrenceAttempts; attempt++)
        {
            await SweepAsync();
        }

        await ShouldGoOnTomorrowAsync(daily, AutomationOccurrenceStatus.DeadLettered);
        (await TimesToldAsync(daily)).Should().Be(0);
        figures.Of("diaspora.automation.retries").Should().Be(Options.MaximumOccurrenceAttempts - 1);
        figures.Of("diaspora.automation.dead_letters").Should().Be(1);

        await RefuseNothingAsync();
        Factory.Clock.MoveTo(due.AddDays(1).AddMinutes(1));
        await SweepAsync();

        (await TimesToldAsync(daily)).Should().Be(1);
    }

    /// <summary>One missed by more than the catch-up window is not sent late.</summary>
    [Fact]
    public async Task A_schedule_goes_on_after_a_moment_that_was_missed()
    {
        using var figures = new Figures(AutomationTelemetry.Tags.Work.Occurrence);
        var daily = await ScheduleDailyAsync(DateTimeOffset.UtcNow.AddHours(2));
        var due = (await OccurrencesOfAsync(daily)).Should().ContainSingle().Subject.DueAt;

        Factory.Clock.MoveTo(due.AddMinutes(Options.OccurrenceCatchUpMinutes + 1));
        await SweepAsync();

        await ShouldGoOnTomorrowAsync(daily, AutomationOccurrenceStatus.Skipped);
        (await TimesToldAsync(daily)).Should().Be(0);
        figures.Of("diaspora.automation.missed").Should().Be(1);

        Factory.Clock.MoveTo(due.AddDays(1).AddMinutes(1));
        await SweepAsync();

        (await TimesToldAsync(daily)).Should().Be(1);
    }

    /// <summary>It was to run once, and nobody asked for another day.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_one_off_that_was_missed_or_given_up_is_over(bool isMissed)
    {
        var once = await ScheduleAsync("once", DateTimeOffset.UtcNow.AddHours(2));
        var due = (await OccurrencesOfAsync(once)).Should().ContainSingle().Subject.DueAt;

        await RefuseRunsOfAsync(once);
        Factory.Clock.MoveTo(due.AddMinutes(isMissed ? Options.OccurrenceCatchUpMinutes + 1 : 1));

        for (var attempt = 1; attempt <= Options.MaximumOccurrenceAttempts; attempt++)
        {
            await SweepAsync();
        }

        (await OccurrencesOfAsync(once)).Should().ContainSingle().Which.Status.Should().Be(
            isMissed ? AutomationOccurrenceStatus.Skipped : AutomationOccurrenceStatus.DeadLettered);

        (await Factory.ReadAsync(context => context.Set<AutomationDefinition>()
            .SingleAsync(rule => rule.Id == once.Automation))).NextRunAt.Should().BeNull();
    }

    /// <summary>Otherwise it would come back for ever.</summary>
    [Fact]
    public async Task A_moment_is_given_up_even_if_the_one_after_it_cannot_be_kept()
    {
        var daily = await ScheduleDailyAsync(DateTimeOffset.UtcNow.AddHours(2));
        var due = (await OccurrencesOfAsync(daily)).Should().ContainSingle().Subject.DueAt;

        await RefuseRunsOfAsync(daily);
        await RefuseAsync<AutomationOccurrence>(
            "INSERT", nameof(AutomationOccurrence.AutomationId), daily.Automation.Value);
        Factory.Clock.MoveTo(due.AddMinutes(1));

        for (var attempt = 1; attempt <= Options.MaximumOccurrenceAttempts + 1; attempt++)
        {
            await SweepAsync();
        }

        var givenUp = (await OccurrencesOfAsync(daily)).Should().ContainSingle().Subject;
        givenUp.Status.Should().Be(AutomationOccurrenceStatus.DeadLettered);
        givenUp.Attempts.Should().Be(Options.MaximumOccurrenceAttempts);
    }

    /// <summary>A pause or a deletion calls the moments of a rule off. One that is left all the same runs nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_moment_whose_rule_is_gone_or_has_stopped_is_called_off(bool isGone)
    {
        var daily = await ScheduleDailyAsync(DateTimeOffset.UtcNow.AddHours(2));
        var due = (await OccurrencesOfAsync(daily)).Should().ContainSingle().Subject.DueAt;

        await Factory.ReadAsync(context =>
        {
            var rule = context.Set<AutomationDefinition>().Where(row => row.Id == daily.Automation);

            return isGone
                ? rule.ExecuteDeleteAsync()
                : rule.ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, AutomationStatus.Paused));
        });

        Factory.Clock.MoveTo(due.AddMinutes(1));
        await SweepAsync();

        (await OccurrencesOfAsync(daily)).Should().ContainSingle()
            .Which.Status.Should().Be(AutomationOccurrenceStatus.Cancelled);
        (await TimesToldAsync(daily)).Should().Be(0);
    }

    // ── Reminders that members set ──────────────────────────────────────────────────────────

    /// <summary>A reminder has one more try, and no more: late, it would be worse than none.</summary>
    [Fact]
    public async Task A_reminder_that_fails_does_not_hold_up_the_others_and_is_given_up_after_two()
    {
        var starts = DateTimeOffset.UtcNow.AddDays(1);
        var (first, firstReminder) = await AskForReminderAsync(starts);
        var (second, secondReminder) = await AskForReminderAsync(starts.AddMinutes(1));

        await RefuseAsync<AutomationReminder>("UPDATE", "Id", firstReminder, "NEW.\"SentAt\" IS NOT NULL");
        Factory.Clock.MoveTo(starts.AddMinutes(-30));
        await SweepAsync();

        using (new AssertionScope())
        {
            (await TimesRemindedAsync(first)).Should().Be(0);
            (await TimesRemindedAsync(second)).Should().Be(1);
            (await ReminderAsync(secondReminder)).State.Should().Be(AutomationReminderState.Sent);

            var waiting = await ReminderAsync(firstReminder);
            waiting.State.Should().Be(AutomationReminderState.Scheduled, "the next sweep tries it again");
            waiting.Attempts.Should().Be(1);
        }

        await SweepAsync();
        await SweepAsync();

        using var _ = new AssertionScope();
        var givenUp = await ReminderAsync(firstReminder);
        givenUp.State.Should().Be(AutomationReminderState.Failed);
        givenUp.Attempts.Should().Be(2);
        (await TimesRemindedAsync(first)).Should().Be(0);
        (await TimesRemindedAsync(second)).Should().Be(1);
    }

    /// <summary>Whatever held it up, it is not tried again either.</summary>
    [Fact]
    public async Task A_reminder_that_would_come_too_late_is_not_sent()
    {
        var starts = DateTimeOffset.UtcNow.AddDays(1);
        var (member, reminder) = await AskForReminderAsync(starts);

        Factory.Clock.MoveTo(starts + AutomationReminder.LateGrace + TimeSpan.FromMinutes(1));
        await SweepAsync();

        (await ReminderAsync(reminder)).State.Should().Be(AutomationReminderState.Failed);
        (await TimesRemindedAsync(member)).Should().Be(0);
    }

    // ── Runs that nobody answered for ───────────────────────────────────────────────────────

    [Fact]
    public async Task A_run_that_cannot_be_closed_does_not_hold_up_the_others()
    {
        var first = await WatchAsync(ViewingSoon);
        var second = await WatchAsync(ViewingSoon);
        var viewing = DateTimeOffset.UtcNow.AddDays(2);
        await AgreeViewingAsync(first.Member, viewing);
        await MoveToAsync(await AgreeViewingAsync(second.Member, viewing.AddMinutes(1)));

        // Nothing is delivered after this, so no answer about either arrives.
        await SweepAsync();
        (await RunsOfAsync(first)).Should().ContainSingle().Which.Status.Should().Be(AutomationRunStatus.Running);

        await RefuseAsync<AutomationRun>("UPDATE", nameof(AutomationRun.AutomationId), first.Automation.Value);
        Factory.Clock.MoveTo(Factory.Clock.UtcNow.AddMinutes(Options.RunTimeoutMinutes + 1));
        await SweepAsync();

        (await RunsOfAsync(first)).Single().Status.Should().Be(AutomationRunStatus.Running);
        (await RunsOfAsync(second)).Single().Status.Should().Be(AutomationRunStatus.TimedOut);

        await RefuseNothingAsync();
        await SweepAsync();

        (await RunsOfAsync(first)).Single().Status.Should().Be(AutomationRunStatus.TimedOut);
    }

    // ── What members set up ─────────────────────────────────────────────────────────────────

    /// <summary>Somebody new with a rule that tells them when this happens.</summary>
    private async Task<Watcher> WatchAsync(string trigger, object? schedule = null)
    {
        var member = await NewMemberAsync();

        var automation = await PostAsync<Created>(Automations, new
        {
            name = "Tell me",
            trigger = new { key = trigger },
            actions = new[] { new { key = "notify.self" } },
            schedule,
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        });

        return new Watcher(member, AutomationId.From(automation.Id));
    }

    /// <summary>Somebody new with a rule that tells them every day at this time.</summary>
    private Task<Watcher> ScheduleDailyAsync(DateTimeOffset at) => ScheduleAsync("daily", at);

    private Task<Watcher> ScheduleAsync(string frequency, DateTimeOffset at) => WatchAsync("manual.run", new
    {
        frequency,
        timezoneMode = "device",
        timeZoneId = "UTC",
        hour = at.UtcDateTime.Hour,
        minute = at.UtcDateTime.Minute
    });

    /// <summary>Somebody new who asks to be reminded an hour before this, and the reminder.</summary>
    private async Task<(Guid Member, Guid Reminder)> AskForReminderAsync(DateTimeOffset starts)
    {
        var member = await NewMemberAsync();

        var reminder = await PostAsync<Asked>($"{Automations}/reminders", new
        {
            subjectKind = "event",
            subjectId = Guid.NewGuid(),
            subjectTitle = "Harvest supper",
            subjectMoment = starts,
            offsetMinutes = 60,
            anchor = "start",
            timeZoneId = "UTC",
            idempotencyKey = Guid.NewGuid().ToString("N")
        });

        return (member, reminder.ReminderId);
    }

    private async Task<Guid> NewMemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        return auth.User.Id;
    }

    private async Task<T> PostAsync<T>(string path, object body) =>
        await IdentityApiClient.ReadDataAsync<T>(await HttpClient.PostAsJsonAsync(path, body));

    private async Task<Guid> AgreeViewingAsync(Guid seeker, DateTimeOffset at)
    {
        var viewing = Guid.NewGuid();

        await PublishAsync(new ViewingScheduledIntegrationEvent
        {
            ViewingId = viewing,
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            SeekerUserId = seeker,
            ScheduledFor = at,
            DurationMinutes = 30,
            IsVirtual = false,
            ScheduledAt = DateTimeOffset.UtcNow
        });

        return viewing;
    }

    /// <summary>A job that everybody can find, so it concerns whoever watches jobs.</summary>
    private async Task<Guid> PublishJobAsync(DateTimeOffset closes)
    {
        var job = Guid.NewGuid();

        await PublishAsync(new JobPublishedIntegrationEvent
        {
            JobId = job,
            EmployerId = Guid.NewGuid(),
            EmployerName = "An employer",
            IsEmployerVerified = true,
            Title = "Software engineer",
            Slug = "software-engineer",
            CategoryKey = "technology",
            Tags = [],
            SkillKeys = [],
            CountryCode = "GB",
            WorkplaceType = "Remote",
            JobType = "FullTime",
            ExperienceLevel = "Mid",
            OffersVisaSponsorship = false,
            OffersRelocationAssistance = false,
            IsSalaryDisclosed = false,
            ClosingAt = closes,
            VacancyCount = 1,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        });

        return job;
    }

    private async Task PublishAsync(Contracts.Events.IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await Factory.DrainOutboxAsync();
    }

    // ── The sweep, and what the database refuses ────────────────────────────────────────────

    private Task SweepAsync() =>
        Factory.Services.GetServices<IHostedService>().OfType<AutomationSchedulerWorker>().Single().RunOnceAsync();

    /// <summary>A sweep takes everything that is due, and other tests share the database.</summary>
    private async Task ForgetWhatIsWaitingAsync() =>
        await Factory.ReadAsync(async context =>
        {
            await context.Set<AutomationOccurrence>().ExecuteDeleteAsync();
            await context.Set<AutomationSubjectHorizon>().ExecuteDeleteAsync();

            return await context.Set<AutomationReminder>().ExecuteDeleteAsync();
        });

    /// <summary>To a minute after the notice about this fell due.</summary>
    private async Task MoveToAsync(Guid subject) =>
        Factory.Clock.MoveTo((await NoticeAsync(subject)).DueAt.AddMinutes(1));

    /// <summary>Somebody calls this row off at the very moment its rule runs, as an edit or a pause does.</summary>
    private Task CallOffWhileItRunsAsync<TRow>(Watcher watcher, Guid row) =>
        TellDatabaseAsync(tableOf => $"""
            CREATE TRIGGER "refused_{++_refusals}" AFTER INSERT ON "{tableOf(typeof(AutomationRun))}"
            WHEN UPPER(NEW."AutomationId") = UPPER('{watcher.Automation.Value:D}')
            BEGIN
                UPDATE "{tableOf(typeof(TRow))}"
                SET "Status" = 'Cancelled', "ClaimedBy" = NULL, "Revision" = "Revision" + 1
                WHERE UPPER("Id") = UPPER('{row:D}');
            END
            """);

    private Task RefuseRunsOfAsync(Watcher watcher) =>
        RefuseAsync<AutomationRun>("INSERT", nameof(AutomationRun.AutomationId), watcher.Automation.Value);

    /// <summary>From now on the database refuses this change to one row, as a broken rule of its own would.</summary>
    private Task RefuseAsync<TRow>(string change, string column, Guid value, string when = "TRUE") =>
        TellDatabaseAsync(tableOf => $"""
            CREATE TRIGGER "refused_{++_refusals}" BEFORE {change} ON "{tableOf(typeof(TRow))}"
            WHEN UPPER(NEW."{column}") = UPPER('{value:D}') AND {when}
            BEGIN SELECT RAISE(ABORT, 'Refused by a test.'); END
            """);

    private async Task RefuseNothingAsync()
    {
        for (; _refusals > 0; _refusals--)
        {
            await TellDatabaseAsync(_ => $"""DROP TRIGGER "refused_{_refusals}" """);
        }
    }

    private async Task TellDatabaseAsync(Func<Func<Type, string>, string> statement) =>
        await Factory.ReadAsync(async context =>
        {
            await using var command = context.Database.GetDbConnection().CreateCommand();
            command.CommandText = statement(row => context.Model.FindEntityType(row)!.GetTableName()!);

            return await command.ExecuteNonQueryAsync();
        });

    protected override void Dispose(bool disposing)
    {
        // For the next class: they share the database and the clock.
        RefuseNothingAsync().GetAwaiter().GetResult();
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    // ── What became of it ───────────────────────────────────────────────────────────────────

    private Task<int> TimesToldAsync(Watcher watcher) =>
        MessagesAsync(watcher.Member, AutomationNotificationKeys.PersonalTemplate);

    private Task<int> TimesRemindedAsync(Guid member) =>
        MessagesAsync(member, AutomationNotificationKeys.ReminderTemplate);

    /// <summary>How many messages of a kind they have, once everything asked for is delivered.</summary>
    private async Task<int> MessagesAsync(Guid member, string template)
    {
        await Factory.DrainOutboxAsync();
        var recipient = UserId.From(member);

        return await Factory.ReadAsync(context => context.Set<Notification>()
            .CountAsync(message => message.RecipientUserId == recipient && message.TemplateKey == template));
    }

    private Task<AutomationSubjectHorizon> NoticeAsync(Guid subject) =>
        Factory.ReadAsync(context => context.Set<AutomationSubjectHorizon>()
            .SingleAsync(notice => notice.SubjectId == subject));

    private Task<List<AutomationOccurrence>> OccurrencesOfAsync(Watcher watcher) =>
        Factory.ReadAsync(context => context.Set<AutomationOccurrence>()
            .Where(occurrence => occurrence.AutomationId == watcher.Automation)
            .OrderBy(occurrence => occurrence.DueAt)
            .ToListAsync());

    /// <summary>The moment that has gone by ended like this, and the same time tomorrow is waiting.</summary>
    private async Task ShouldGoOnTomorrowAsync(Watcher watcher, AutomationOccurrenceStatus ended)
    {
        var occurrences = await OccurrencesOfAsync(watcher);

        occurrences.Select(occurrence => occurrence.Status)
            .Should().Equal(ended, AutomationOccurrenceStatus.Pending);

        occurrences[^1].DueAt.Should().Be(occurrences[0].DueAt.AddDays(1));
    }

    private Task<AutomationReminder> ReminderAsync(Guid reminder)
    {
        var id = AutomationReminderId.From(reminder);

        return Factory.ReadAsync(context => context.Set<AutomationReminder>().SingleAsync(row => row.Id == id));
    }

    private Task<List<AutomationRun>> RunsOfAsync(Watcher watcher) =>
        Factory.ReadAsync(context => context.Set<AutomationRun>()
            .Where(run => run.AutomationId == watcher.Automation)
            .ToListAsync());

    private sealed record Watcher(Guid Member, AutomationId Automation);

    private sealed record Created(Guid Id);

    private sealed record Asked(Guid ReminderId);

    /// <summary>
    /// What the sweep counts about one kind of thing that is due. Other hosts run beside this one and share the meter,
    /// and none of them sweeps.
    /// </summary>
    private sealed class Figures : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Dictionary<string, long> _counted = [];

        public Figures(string kind)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == AutomationTelemetry.SourceName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };

            _listener.SetMeasurementEventCallback<long>((instrument, count, tags, _) =>
            {
                if (tags.ToArray().Any(tag => tag.Key == "kind" && Equals(tag.Value, kind)))
                {
                    lock (_counted)
                    {
                        _counted[instrument.Name] = _counted.GetValueOrDefault(instrument.Name) + count;
                    }
                }
            });

            _listener.Start();
        }

        public long Of(string name)
        {
            lock (_counted)
            {
                return _counted.GetValueOrDefault(name);
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
