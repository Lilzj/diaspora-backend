using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Automation.Infrastructure.Hosting;
using Diaspora.Modules.Automation.Options;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Scheduling;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Diaspora.UnitTests.Automation;

/// <summary>
/// How the sweep goes on after something in it failed (24 Dec 2026). What takes a database is in
/// <c>AutomationSweepTests</c>, in the integration suite.
/// <para>
/// There is no engine here, and no rule can be read. So a notice or a moment that is due always fails.
/// </para>
/// </summary>
public sealed class AutomationSchedulerWorkerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    private readonly IAutomationRepository _automations = Substitute.For<IAutomationRepository>();
    private readonly IAutomationOccurrenceRepository _occurrences = Substitute.For<IAutomationOccurrenceRepository>();
    private readonly IAutomationSubjectHorizonRepository _horizons =
        Substitute.For<IAutomationSubjectHorizonRepository>();
    private readonly IAutomationReminderRepository _reminders = Substitute.For<IAutomationReminderRepository>();
    private readonly IAutomationRunRepository _runs = Substitute.For<IAutomationRunRepository>();
    private readonly IIntegrationEventPublisher _publisher = Substitute.For<IIntegrationEventPublisher>();
    private readonly IDistributedLock _locks = Substitute.For<IDistributedLock>();
    private readonly AutomationOptions _options = new();

    public AutomationSchedulerWorkerTests()
    {
        _automations.GetAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException());
        _automations.GetWithRuleAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException());
    }

    [Fact]
    public async Task A_pass_that_fails_leaves_the_next_ones_their_turn()
    {
        var reminder = Due();
        Swept(reminder);
        _occurrences.ListDueAsync(default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException());
        _horizons.ListDueAsync(default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException());
        _runs.ListStaleRunningAsync(default, default).ThrowsAsyncForAnyArgs(new InvalidOperationException());

        await SweepAsync();

        reminder.State.Should().Be(AutomationReminderState.Sent);
        await _runs.ReceivedWithAnyArgs(1).DeleteOlderThanAsync(default);
    }

    /// <summary>A call that ran out of time throws what a shutdown throws, and nothing is shutting down.</summary>
    [Fact]
    public async Task One_that_ran_out_of_time_does_not_hold_up_the_others()
    {
        var (first, second) = (Due(), Due());
        Swept(first, second);
        _publisher.PublishAsync(AboutThe(first), Arg.Any<CancellationToken>()).ThrowsAsync(new TaskCanceledException());

        await SweepAsync();

        first.State.Should().Be(AutomationReminderState.Scheduled, "the next sweep tries it again");
        first.Attempts.Should().Be(1);
        second.State.Should().Be(AutomationReminderState.Sent);
    }

    [Fact]
    public async Task A_shutdown_stops_it_and_is_not_counted_as_a_failure()
    {
        using var shutdown = new CancellationTokenSource();
        var (first, second) = (Due(), Due());
        Swept(first, second);
        _publisher.PublishAsync(AboutThe(first), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await shutdown.CancelAsync();
            shutdown.Token.ThrowIfCancellationRequested();
        });

        var sweep = () => SweepAsync(shutdown.Token);

        await sweep.Should().ThrowAsync<OperationCanceledException>();
        first.Attempts.Should().Be(0);
        second.State.Should().Be(AutomationReminderState.Scheduled, "it is the next one's, after the restart");
        await _runs.DidNotReceiveWithAnyArgs().DeleteOlderThanAsync(default);
    }

    [Fact]
    public async Task One_that_fails_before_anything_ran_is_counted_too()
    {
        var (notice, moment) = (Notice(), Moment());
        Swept(notice, moment);

        await SweepAsync();

        var tried = new { Status = AutomationOccurrenceStatus.Pending, Attempts = 1 };
        notice.Should().BeEquivalentTo(tried);
        moment.Should().BeEquivalentTo(tried);
        await _horizons.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
        await _occurrences.Received(2).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>One given up does not come back. So what was kept after it, and not with it, could be lost for good.</summary>
    [Fact]
    public async Task A_moment_that_is_given_up_is_kept_in_one_save_with_the_one_after_it()
    {
        var daily = Daily();
        var moment = Moment(daily.Id);
        var (kept, added) = (new List<(AutomationOccurrenceStatus Status, int After)>(), 0);
        Swept(Notice(), moment);
        _options.MaximumOccurrenceAttempts = 1;
        _automations.GetAsync(daily.Id, Arg.Any<CancellationToken>()).Returns(daily);
        _occurrences.ListPendingForAutomationAsync(daily.Id, Arg.Any<CancellationToken>()).Returns([moment]);
        _occurrences.WhenForAnyArgs(store => store.Add(default!)).Do(_ => added++);
        _occurrences.WhenForAnyArgs(store => store.SaveChangesAsync(default)).Do(_ => kept.Add((moment.Status, added)));

        await SweepAsync();

        kept.Should().Equal((AutomationOccurrenceStatus.Claimed, 0), (AutomationOccurrenceStatus.DeadLettered, 1));
    }

    /// <summary>It took so long that its claim ran out, and another instance took both.</summary>
    [Fact]
    public async Task A_failure_is_not_counted_on_what_another_instance_holds_by_now()
    {
        var (notice, moment) = (Notice(), Moment());
        var (later, held) = (Now.AddHours(1), TimeSpan.FromMinutes(5));
        Swept(notice, moment);
        _horizons.GetAsync(notice.Id, Arg.Any<CancellationToken>()).Returns(
            _ => notice, _ => notice.TryClaim("another", later, held) ? notice : null);
        _occurrences.GetAsync(moment.Id, Arg.Any<CancellationToken>()).Returns(
            _ => moment, _ => moment.TryClaim("another", later, held) ? moment : null);

        await SweepAsync();

        var theirs = new { Status = AutomationOccurrenceStatus.Claimed, ClaimedBy = "another" };
        notice.Should().BeEquivalentTo(theirs);
        moment.Should().BeEquivalentTo(theirs);
    }

    [Fact]
    public async Task A_run_whose_answer_came_after_the_list_was_read_keeps_it()
    {
        var run = AutomationRun.Start(
            AutomationId.New(), "Tell me", Guid.NewGuid(), AutomationOwnerKind.User, AutomationRunReason.DomainEvent,
            "an event", "job.closingSoon", "A job closes soon.", Now, Now, "a correlation", isSimulated: false,
            chainDepth: 0, "a chain");
        Swept();
        _runs.GetWithOutcomesAsync(run.Id, Arg.Any<CancellationToken>()).Returns(run);
        _runs.ListStaleRunningAsync(default, default).ReturnsForAnyArgs(_ =>
        {
            run.CompleteFromOutcomes(Now);
            return [run];
        });

        await SweepAsync();

        run.Status.Should().Be(AutomationRunStatus.Completed);
    }

    [Fact]
    public async Task One_that_was_taken_back_or_moved_since_the_list_was_read_is_left_alone()
    {
        var (takenBack, moved, notice) = (Due(), Due(), Notice());
        Swept(takenBack, moved);
        _horizons.GetAsync(notice.Id, Arg.Any<CancellationToken>()).Returns(notice);
        _horizons.ListDueAsync(default, default).ReturnsForAnyArgs(_ =>
        {
            notice.Rebase(Now.AddDays(3), Now.AddDays(2), [], notice.SubjectTitle, notice.Summary, notice.Values);
            return [notice];
        });
        _reminders.ListDueAsync(default, default).ReturnsForAnyArgs(_ =>
        {
            takenBack.Cancel();
            moved.Reschedule(Now.AddDays(1), Now.AddDays(1).AddHours(-1));
            return [takenBack, moved];
        });

        await SweepAsync();

        takenBack.State.Should().Be(AutomationReminderState.Cancelled);
        moved.State.Should().Be(AutomationReminderState.Scheduled);
        notice.Attempts.Should().Be(0);
        await _publisher.DidNotReceiveWithAnyArgs()
            .PublishAsync(Arg.Any<AutomationDeliveryRequestedIntegrationEvent>());
    }

    [Fact]
    public async Task One_that_is_taken_back_while_it_fails_stays_taken_back()
    {
        var reminder = Due();
        Swept(reminder);
        _publisher.PublishAsync(AboutThe(reminder), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            reminder.Cancel();
            return Task.FromException(new InvalidOperationException());
        });

        await SweepAsync();

        reminder.State.Should().Be(AutomationReminderState.Cancelled);
        reminder.Attempts.Should().Be(0);
    }

    [Fact]
    public async Task Nothing_is_looked_at_while_another_instance_sweeps()
    {
        _locks.TryAcquireAsync(default!, default).ReturnsForAnyArgs((ILeaseHandle?)null);

        await SweepAsync();

        await _occurrences.DidNotReceiveWithAnyArgs().ListDueAsync(default, default);
        await _runs.DidNotReceiveWithAnyArgs().DeleteOlderThanAsync(default);
    }

    private static AutomationReminder Due()
    {
        var reminder = AutomationReminder.Configure(
            UserId.New(), AutomationSubjectKinds.Job, Guid.NewGuid(), "Kitchen help",
            Now.AddMinutes(59), 60, "start", "UTC", Now.AddDays(-1));
        reminder.MarkScheduled(Now.AddMinutes(-1));

        return reminder;
    }

    private static AutomationSubjectHorizon Notice() => AutomationSubjectHorizon.Schedule(
        "job.closingSoon", AutomationSubjectKinds.Job, Guid.NewGuid(), "Kitchen help", Now.AddHours(23),
        Now.AddMinutes(-1), "UTC", [], string.Empty, "A job closes soon.", Now.AddDays(-1));

    private static AutomationOccurrence Moment(AutomationId? automation = null) => AutomationOccurrence.Schedule(
        automation ?? AutomationId.New(), Guid.NewGuid(), Now.AddMinutes(-1), "UTC", "08:59", Now.AddDays(-1));

    /// <summary>Somebody's own, every day a minute before now.</summary>
    private static AutomationDefinition Daily()
    {
        var member = UserId.New();
        var automation = AutomationDefinition.Create(
            AutomationOwnerKind.User, member.Value, "Ama", member, "Tell me", string.Empty, AutomationSource.Builder,
            null, "manual.run", "{}", activateImmediately: true, Now.AddDays(-1), null);
        automation.SetSchedule(
            AutomationFrequency.Daily, AutomationTimezoneMode.Device, "UTC", 8, 59, null, null, null, null, null,
            null, null, null);

        return automation;
    }

    /// <summary>These two are all there is to do.</summary>
    private void Swept(AutomationSubjectHorizon notice, AutomationOccurrence moment)
    {
        Swept();
        _horizons.ListDueAsync(default, default).ReturnsForAnyArgs([notice]);
        _horizons.GetAsync(notice.Id, Arg.Any<CancellationToken>()).Returns(notice);
        _occurrences.ListDueAsync(default, default).ReturnsForAnyArgs([moment]);
        _occurrences.GetAsync(moment.Id, Arg.Any<CancellationToken>()).Returns(moment);
    }

    /// <summary>These reminders are all there is to do.</summary>
    private void Swept(params AutomationReminder[] reminders)
    {
        _occurrences.ListDueAsync(default, default).ReturnsForAnyArgs([]);
        _horizons.ListDueAsync(default, default).ReturnsForAnyArgs([]);
        _reminders.ListDueAsync(default, default).ReturnsForAnyArgs(reminders);
        _runs.ListStaleRunningAsync(default, default).ReturnsForAnyArgs([]);

        foreach (var reminder in reminders)
        {
            _reminders.GetAsync(reminder.Id, Arg.Any<CancellationToken>()).Returns(reminder);
        }
    }

    private static AutomationDeliveryRequestedIntegrationEvent AboutThe(AutomationReminder reminder) =>
        Arg.Is<AutomationDeliveryRequestedIntegrationEvent>(asked => asked.ActionId == reminder.Id.Value);

    private async Task SweepAsync(CancellationToken cancellationToken = default)
    {
        await using var services = new ServiceCollection()
            .AddSingleton(_automations)
            .AddSingleton(_occurrences)
            .AddSingleton(_horizons)
            .AddSingleton(_reminders)
            .AddSingleton(_runs)
            .AddSingleton(_publisher)
            .AddSingleton<IClock>(new FakeClock(Now))
            .AddSingleton<ILogger<AutomationScheduleService>>(NullLogger<AutomationScheduleService>.Instance)
            .AddScoped<AutomationScheduleService>()
            .BuildServiceProvider();

        using var worker = new AutomationSchedulerWorker(
            services.GetRequiredService<IServiceScopeFactory>(),
            _locks,
            Microsoft.Extensions.Options.Options.Create(_options),
            NullLogger<AutomationSchedulerWorker>.Instance);

        await worker.RunOnceAsync(cancellationToken);
    }
}
