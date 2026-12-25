using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Automation.Observability;
using Diaspora.Modules.Automation.Options;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Operations.Scheduling;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Automation.Infrastructure.Hosting;

/// <summary>
/// The sweep that makes time-based automation happen.
/// <para>
/// <b>Not a second scheduler.</b> B17's shipped <c>InMemoryJobScheduler</c> documents itself as
/// non-durable — "jobs do not survive a restart… anything that must happen goes through the outbox" —
/// and a member's 07:45 reminder must happen. What this owns is a durable due-store with a claim
/// protocol, which is precisely the half that implementation says it lacks. It registers no job type,
/// no cron expression and no handler dispatch, and it takes B17's distributed lease rather than
/// inventing a lock.
/// </para>
/// <para>
/// <b>Five passes, in an order that matters.</b> Due occurrences first, because they are the thing a
/// member is waiting for. Dated subjects next — Wave 12's horizon store — because a horizon that fires
/// may schedule a reminder, and one created this cycle should be swept by this cycle. Reminders third.
/// Stale runs fourth, so a run whose settlement never arrived stops sitting mid-flight. Retention last,
/// because it is the only one that can be skipped without anybody noticing.
/// </para>
/// <para>
/// <b>One that fails does not hold up the others (24 Dec 2026).</b> Every due row is handled in a scope of
/// its own, and so is every automation that watches a dated subject. A failure is counted outside the scope
/// that failed, so the row is tried again at the next sweep, until it has failed often enough to be given up.
/// A pass that fails leaves the next one its turn.
/// </para>
/// <para>
/// <b>Every pass is idempotent and every pass is bounded.</b> A sweep that could not take the lease
/// skips the cycle rather than queueing behind the instance that did: by the time it acquired, the
/// work would be done.
/// </para>
/// </summary>
public sealed class AutomationSchedulerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly IDistributedLock _locks;
    private readonly IOptions<AutomationOptions> _options;
    private readonly ILogger<AutomationSchedulerWorker> _logger;

    public AutomationSchedulerWorker(
        IServiceScopeFactory scopes,
        IDistributedLock locks,
        IOptions<AutomationOptions> options,
        ILogger<AutomationSchedulerWorker> logger)
    {
        _scopes = scopes;
        _locks = locks;
        _options = options;
        _logger = logger;
    }

    /// <summary>Who holds what this process claims.</summary>
    private static string ClaimOwner { get; } = $"{Environment.MachineName}:{Environment.ProcessId}";

    private TimeSpan ClaimFor => TimeSpan.FromMinutes(_options.Value.OccurrenceClaimMinutes);

    /// <summary>
    /// The cadence.
    /// <para>
    /// <b>A <see cref="PeriodicTimer"/> rather than <c>Task.Delay</c>, and the catch lives one frame
    /// down.</b> B22's maintenance worker records the same shape and the same reason: the platform's
    /// guardrail reports any loop containing both a delay and a catch, because that pair is what a
    /// hand-rolled retry looks like — and a sweep is not a retry. There is no backoff here and there
    /// must not be: a failed sweep re-reads the same durable rows on the next tick, so the interval is
    /// a cadence rather than a recovery strategy.
    /// </para>
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.EnableSweep)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.Value.SweepIntervalSeconds));

        // A short pause before the first sweep. A host that has just started is still opening
        // connections and running migrations, and a sweep that raced them would fail once per
        // deployment for no reason anybody could act on.
        using var startup = new PeriodicTimer(TimeSpan.FromSeconds(20));

        if (!await startup.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            await SweepOnceAsync(stoppingToken).ConfigureAwait(false);

            if (!await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                return;
            }
        }
    }

    /// <summary>
    /// One cycle, with the catch that must not take the host down.
    /// <para>
    /// Its own method so the loop above contains no catch clause at all — see the cadence note.
    /// </para>
    /// </summary>
    private async Task SweepOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunOnceAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown. Not a failure.
        }
        catch (Exception exception)
        {
            // Never fatal. A sweep that threw must not take the host down or stop every later sweep;
            // the next tick re-reads the same durable rows and tries again.
            _logger.LogError(exception, "The automation sweep failed. It will run again.");
        }
    }

    /// <summary>
    /// Every pass once, unless another instance is at it. Public so the test suite can drive it without a timer.
    /// </summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var lease = await _locks.TryAcquireAsync(
            AutomationModuleMetadata.SchedulerLeaseResource,
            TimeSpan.FromMinutes(5),
            cancellationToken);

        if (lease is null)
        {
            return;
        }

        await PassAsync("occurrences", SweepOccurrencesAsync, cancellationToken);
        await PassAsync("subject horizons", SweepSubjectHorizonsAsync, cancellationToken);
        await PassAsync("reminders", SweepRemindersAsync, cancellationToken);
        await PassAsync("stale runs", SweepStaleRunsAsync, cancellationToken);
        await PassAsync("retention", SweepRetentionAsync, cancellationToken);
    }

    /// <summary>One pass. If it fails the next one still has its turn, and what it did not reach is still due.</summary>
    private async Task PassAsync(
        string name,
        Func<IServiceProvider, CancellationToken, Task> pass,
        CancellationToken cancellationToken) =>
        await TryAsync(
            services => pass(services, cancellationToken),
            exception => _logger.LogError(
                exception, "The {Pass} pass of the automation sweep failed. It will run again.", name),
            cancellationToken);

    /// <summary>
    /// Does what is due about one row. If that fails it is counted, in the first of these ways that can be
    /// stored.
    /// </summary>
    private async Task HandleAsync(
        Func<IServiceProvider, Task> handle,
        Func<IServiceProvider, Task>[] recordFailure,
        Action<Exception> log,
        CancellationToken cancellationToken)
    {
        if (await TryAsync(handle, log, cancellationToken))
        {
            return;
        }

        foreach (var record in recordFailure)
        {
            if (await TryAsync(record, log, cancellationToken))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Does one piece of work in a scope of its own, and says whether it went through.
    /// <para>
    /// The scope is what keeps a failure to itself. It has one database context, and a context whose save
    /// failed is of no more use to anybody, so it goes with the work it failed.
    /// </para>
    /// <para>
    /// A shutdown is no failure and is passed on. A call that merely timed out is one, although it throws the
    /// same exception, so it is the token that is asked.
    /// </para>
    /// </summary>
    private async Task<bool> TryAsync(
        Func<IServiceProvider, Task> work, Action<Exception> log, CancellationToken cancellationToken)
    {
        using var scope = _scopes.CreateScope();

        try
        {
            await work(scope.ServiceProvider);
            return true;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            log(exception);
            return false;
        }
    }

    /// <summary>
    /// Fans a due dated subject out to every automation that watches its trigger — Wave 12.
    /// <para>
    /// <b>Second in the order, and immediately after occurrences, for the same reason they are first:
    /// a member is waiting for it.</b> Before reminders, because a horizon that fires may itself
    /// schedule one through <c>reminder.schedule</c>, and a reminder created this cycle should be
    /// considered by this cycle's reminder pass rather than waiting a full interval.
    /// </para>
    /// <para>
    /// <b>The fan-out takes the engine's own path, automation by automation.</b> That is the whole reason
    /// this store holds one row per subject rather than one per watcher: matching happens now, against the
    /// automations that exist now, through exactly the path an event-driven trigger takes — the same
    /// idempotency, the same lease, the same chain and rate ceilings, the same conditions, the same
    /// history.
    /// </para>
    /// </summary>
    private async Task SweepSubjectHorizonsAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var due = await services.GetRequiredService<IAutomationSubjectHorizonRepository>().ListDueAsync(
            services.GetRequiredService<IClock>().UtcNow, _options.Value.SweepBatchSize, cancellationToken);

        foreach (var horizon in due)
        {
            await HandleAsync(
                row => FireSubjectHorizonAsync(row, horizon.Id, cancellationToken),
                [row => RecordSubjectHorizonFailureAsync(row, horizon.Id, cancellationToken)],
                exception => _logger.LogError(
                    exception,
                    "Subject horizon {HorizonId} on {TriggerKey} failed.",
                    horizon.Id.Value, horizon.TriggerKey),
                cancellationToken);
        }
    }

    private async Task FireSubjectHorizonAsync(
        IServiceProvider services, AutomationSubjectHorizonId id, CancellationToken cancellationToken)
    {
        var horizons = services.GetRequiredService<IAutomationSubjectHorizonRepository>();
        var clock = services.GetRequiredService<IClock>();
        var now = clock.UtcNow;

        var horizon = await horizons.GetAsync(id, cancellationToken);

        // Asked again, because the subject can have been moved or taken away since the list was read.
        if (horizon is null || horizon.DueAt > now || !horizon.TryClaim(ClaimOwner, now, ClaimFor))
        {
            return;
        }

        // Kept before anything is tried, so the attempt counts whatever comes of it.
        await horizons.SaveChangesAsync(cancellationToken);

        AutomationTelemetry.SchedulerLag.Record(
            (now - horizon.DueAt).TotalMilliseconds,
            new KeyValuePair<string, object?>("zone", horizon.TimeZoneId));

        // The subject's own moment has passed. Telling somebody a job is "about to close" after it
        // closed is worse than silence, and unlike the catch-up window this is not a question of
        // how late the sweep is — the thing itself is over.
        if (horizon.SubjectMoment <= now)
        {
            horizon.Skip(
                "The moment this was about had already passed, so nothing was run.", now);
            await horizons.SaveChangesAsync(cancellationToken);

            // B24-G11. A moment that passed is the one kind of scheduling failure that leaves no
            // trace in a lag histogram — the samples it would have contributed are precisely the
            // ones never taken. A DST fault shows up here as a spike in one zone and nowhere else.
            AutomationTelemetry.MissedOccurrence(
                AutomationTelemetry.Tags.Work.Horizon, horizon.TimeZoneId);

            return;
        }

        var allRan = await RunWatchersAsync(
            services,
            id,
            new AutomationTriggerContext
            {
                TriggerKey = horizon.TriggerKey,

                // The horizon row is the idempotency subject, exactly as an occurrence is. Two
                // instances racing, a lapsed claim reclaimed, or a restart mid-fan-out all name
                // the same identity, so the engine's per-automation barrier catches them.
                TriggerEventId = $"horizon:{horizon.Id.Value:N}",
                ConcernedOwnerIds = horizon.Owners(),
                SubjectType = horizon.SubjectKind,
                SubjectId = horizon.SubjectId,
                SubjectTitle = horizon.SubjectTitle,
                SubjectMoment = horizon.SubjectMoment,
                SubjectTimeZoneId = horizon.TimeZoneId,
                Summary = horizon.Summary,
                OccurredAt = horizon.DueAt,
                Values = AutomationSubjectHorizonService.ReadValues(horizon.Values)
            },
            cancellationToken);

        if (!allRan)
        {
            await RecordSubjectHorizonFailureAsync(services, id, cancellationToken);
            return;
        }

        horizon.Complete(clock.UtcNow);
        await horizons.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Runs every automation that watches this subject, each in a scope of its own, and says whether all of
    /// them went through.
    /// <para>
    /// One that fails does not keep the ones after it from running. The subject is then tried again, and the
    /// engine knows those that ran by their run, so nobody is told twice.
    /// </para>
    /// </summary>
    private async Task<bool> RunWatchersAsync(
        IServiceProvider services,
        AutomationSubjectHorizonId id,
        AutomationTriggerContext context,
        CancellationToken cancellationToken)
    {
        var allRan = true;

        foreach (var watcher in await services.GetRequiredService<AutomationEngine>()
                     .ListMatchingAsync(context, cancellationToken))
        {
            allRan &= await TryAsync(
                own => RunWatcherAsync(own, watcher.Id, context, cancellationToken),
                exception => _logger.LogError(
                    exception,
                    "Subject horizon {HorizonId} on {TriggerKey} failed for automation {AutomationId}.",
                    id.Value, context.TriggerKey, watcher.Id.Value),
                cancellationToken);
        }

        return allRan;
    }

    private static async Task RunWatcherAsync(
        IServiceProvider services,
        AutomationId id,
        AutomationTriggerContext context,
        CancellationToken cancellationToken)
    {
        var automation = await services.GetRequiredService<IAutomationRepository>()
            .GetAsync(id, cancellationToken);

        if (automation is not null)
        {
            await services.GetRequiredService<AutomationEngine>().RunOneAsync(
                automation, context, AutomationRunReason.DomainEvent, isSimulated: false, cancellationToken);
        }
    }

    private async Task RecordSubjectHorizonFailureAsync(
        IServiceProvider services, AutomationSubjectHorizonId id, CancellationToken cancellationToken)
    {
        var horizons = services.GetRequiredService<IAutomationSubjectHorizonRepository>();
        var horizon = await horizons.GetAsync(id, cancellationToken);

        // Only while it is still held here. If its subject was moved or taken away in the meantime, that stands.
        if (horizon?.ClaimedBy != ClaimOwner)
        {
            return;
        }

        horizon.RecordFailure(
            "The platform could not run this.", _options.Value.MaximumOccurrenceAttempts,
            services.GetRequiredService<IClock>().UtcNow);
        await horizons.SaveChangesAsync(cancellationToken);

        if (horizon.Status == AutomationOccurrenceStatus.DeadLettered)
        {
            // B24-G30: §19's dimensions, and the attempt count as a bucket rather than a
            // value so a retry ceiling change cannot widen the metric.
            AutomationTelemetry.DeadLettered(
                AutomationTelemetry.Tags.Work.Horizon, horizon.TriggerKey, horizon.Attempts);
        }
        else
        {
            // B24-G29: the retry the platform has always performed and never counted. A
            // dead letter is the end of a story whose middle was invisible.
            AutomationTelemetry.Retried(
                AutomationTelemetry.Tags.Work.Horizon, horizon.TriggerKey);
        }
    }

    /// <summary>
    /// Claims every due occurrence and runs it.
    /// <para>
    /// The claim is what makes this safe across instances: a row moves to <c>Claimed</c> with an
    /// expiry, and a second instance whose lease attempt failed would in any case find nothing to take.
    /// The expiry is what makes it safe across a crash — an instance that dies mid-run leaves a claim
    /// that lapses rather than an occurrence nobody may touch.
    /// </para>
    /// </summary>
    private async Task SweepOccurrencesAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var due = await services.GetRequiredService<IAutomationOccurrenceRepository>().ListDueAsync(
            services.GetRequiredService<IClock>().UtcNow, _options.Value.SweepBatchSize, cancellationToken);

        foreach (var occurrence in due)
        {
            await HandleAsync(
                row => RunOccurrenceAsync(row, occurrence.Id, cancellationToken),
                [
                    row => RecordOccurrenceFailureAsync(row, occurrence.Id, withRule: true, cancellationToken),

                    // Its rule may be the very thing that cannot be read or stored.
                    row => RecordOccurrenceFailureAsync(row, occurrence.Id, withRule: false, cancellationToken)
                ],
                exception => _logger.LogError(
                    exception,
                    "Occurrence {OccurrenceId} for automation {AutomationId} failed.",
                    occurrence.Id.Value, occurrence.AutomationId.Value),
                cancellationToken);
        }
    }

    private async Task RunOccurrenceAsync(
        IServiceProvider services, AutomationOccurrenceId id, CancellationToken cancellationToken)
    {
        var occurrences = services.GetRequiredService<IAutomationOccurrenceRepository>();
        var clock = services.GetRequiredService<IClock>();
        var now = clock.UtcNow;

        var occurrence = await occurrences.GetAsync(id, cancellationToken);

        if (occurrence is null || !occurrence.TryClaim(ClaimOwner, now, ClaimFor))
        {
            return;
        }

        // Kept before anything is tried, so the attempt counts whatever comes of it.
        await occurrences.SaveChangesAsync(cancellationToken);

        AutomationTelemetry.SchedulerLag.Record(
            (now - occurrence.DueAt).TotalMilliseconds,
            new KeyValuePair<string, object?>("zone", occurrence.TimeZoneId));

        var automation = await services.GetRequiredService<IAutomationRepository>()
            .GetWithRuleAsync(occurrence.AutomationId, cancellationToken);

        // The catch-up policy, applied. An occurrence more than one window late is skipped with a
        // record rather than fired: a daily reminder that arrives eleven hours late is worse than
        // one that does not arrive, and history has to show it was skipped and why.
        if (!AutomationScheduleCalculator.IsWithinCatchUp(
                occurrence.DueAt, now, _options.Value.OccurrenceCatchUpMinutes))
        {
            occurrence.Skip(
                "This was missed by more than the platform's catch-up window, so it was not run.",
                now);
            await GoOnAsync(services, automation, cancellationToken);

            AutomationTelemetry.MissedOccurrence(
                AutomationTelemetry.Tags.Work.Occurrence, occurrence.TimeZoneId);

            return;
        }

        if (automation is null || !automation.IsRunnable(now))
        {
            occurrence.Cancel("The automation is no longer running.", now);
            await occurrences.SaveChangesAsync(cancellationToken);

            // B24-G45. A scheduled moment cancelled because its rule is gone or stopped. Healthy
            // and expected — a member pauses an automation and its pending moments unwind — and
            // worth counting because a sweep that suddenly cancels everything it claims is a
            // deployment that has lost its definitions, which no other instrument would show.
            AutomationTelemetry.RunSkipped(
                automation?.TriggerKey ?? AutomationTelemetry.Tags.UnknownTrigger,
                AutomationTelemetry.Tags.Skip.TargetUnavailable);

            return;
        }

        await services.GetRequiredService<AutomationEngine>().RunOneAsync(
            automation,
            new AutomationTriggerContext
            {
                TriggerKey = automation.TriggerKey,

                // The occurrence is the idempotency subject. A restart mid-dispatch, a clock
                // adjustment or two instances racing produce one run, because they would all
                // name the same moment.
                TriggerEventId = $"occurrence:{occurrence.Id.Value:N}",
                ConcernedOwnerIds = [automation.OwnerId],
                Summary = $"Scheduled for {AutomationScheduleCalculator.Describe(occurrence.DueAt, occurrence.TimeZoneId)}",
                OccurredAt = occurrence.DueAt
            },
            AutomationRunReason.Schedule,
            isSimulated: false,
            cancellationToken);

        occurrence.Complete(clock.UtcNow);

        // The next moment, derived after the run rather than before it, so a schedule that just
        // expired on its run limit does not get one. Kept in one save with how this one ended.
        await services.GetRequiredService<AutomationScheduleService>()
            .SynchroniseAsync(automation, cancellationToken);
    }

    /// <summary>
    /// Keeps that a moment was missed or given up, in one save with the moment after it: the schedule goes on
    /// (24 Dec 2026). A one-off had its moment, and nothing comes after it.
    /// </summary>
    private static async Task GoOnAsync(
        IServiceProvider services, AutomationDefinition? automation, CancellationToken cancellationToken)
    {
        if (automation is { Frequency: not AutomationFrequency.Once })
        {
            await services.GetRequiredService<AutomationScheduleService>()
                .SynchroniseAsync(automation, cancellationToken);
            return;
        }

        automation?.SetNextRunAt(null);
        await services.GetRequiredService<IAutomationOccurrenceRepository>().SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Counts that a moment failed, and gives it up after the last attempt. The schedule goes on then, which
    /// takes its rule. Without it (<paramref name="withRule"/>) the moment is given up alone, because one that
    /// could not be given up would come back for ever.
    /// </summary>
    private async Task RecordOccurrenceFailureAsync(
        IServiceProvider services, AutomationOccurrenceId id, bool withRule, CancellationToken cancellationToken)
    {
        var occurrences = services.GetRequiredService<IAutomationOccurrenceRepository>();
        var occurrence = await occurrences.GetAsync(id, cancellationToken);

        // Only while it is still held here. If its automation was changed in the meantime, that stands.
        if (occurrence?.ClaimedBy != ClaimOwner)
        {
            return;
        }

        var automation = withRule
            ? await services.GetRequiredService<IAutomationRepository>()
                .GetAsync(occurrence.AutomationId, cancellationToken)
            : null;
        var trigger = automation?.TriggerKey ?? AutomationTelemetry.Tags.UnknownTrigger;

        occurrence.RecordFailure(
            "The platform could not run this.", _options.Value.MaximumOccurrenceAttempts,
            services.GetRequiredService<IClock>().UtcNow);

        if (occurrence.Status != AutomationOccurrenceStatus.DeadLettered)
        {
            // It waits for the next sweep, and so does the moment after it.
            await occurrences.SaveChangesAsync(cancellationToken);
            AutomationTelemetry.Retried(AutomationTelemetry.Tags.Work.Occurrence, trigger);
            return;
        }

        await GoOnAsync(services, automation, cancellationToken);
        AutomationTelemetry.DeadLettered(
            AutomationTelemetry.Tags.Work.Occurrence, trigger, occurrence.Attempts);
    }

    /// <summary>
    /// Delivers every reminder that has come due.
    /// <para>
    /// Publishes a fact and stops, exactly as the engine does. B13 decides the channel, applies the
    /// member's quiet hours in their own timezone and de-duplicates; this pass decides only that the
    /// moment arrived.
    /// </para>
    /// </summary>
    private async Task SweepRemindersAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var due = await services.GetRequiredService<IAutomationReminderRepository>().ListDueAsync(
            services.GetRequiredService<IClock>().UtcNow, _options.Value.SweepBatchSize, cancellationToken);

        foreach (var reminder in due)
        {
            await HandleAsync(
                row => SendReminderAsync(row, reminder.Id, cancellationToken),
                [row => RecordReminderFailureAsync(row, reminder.Id, cancellationToken)],
                exception => _logger.LogError(
                    exception, "Reminder {ReminderId} could not be published.", reminder.Id.Value),
                cancellationToken);
        }
    }

    private static async Task SendReminderAsync(
        IServiceProvider services, AutomationReminderId id, CancellationToken cancellationToken)
    {
        var reminders = services.GetRequiredService<IAutomationReminderRepository>();
        var now = services.GetRequiredService<IClock>().UtcNow;

        var reminder = await reminders.GetAsync(id, cancellationToken);

        // Asked again, because it can have been moved or taken back since the list was read.
        if (reminder is null || !IsDue(reminder, now))
        {
            return;
        }

        // Too long past the moment it was about (`AutomationReminder.LateGrace`). A late reminder
        // is worse than none, so it is failed with a visible state rather than delivered.
        //
        // The reason names the subject's own kind. Wave 11 said "the event had already started"
        // whatever the reminder was about, which was true while every reminder was an event and
        // became a description of something that did not happen the moment a job closing or a
        // viewing appointment could also be reminded about.
        if (reminder.IsTooLateToSend(now))
        {
            reminder.Abandon(AutomationSubjectKinds.LateReason(reminder.SubjectKind));
            await reminders.SaveChangesAsync(cancellationToken);
            return;
        }

        await services.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(
            new AutomationDeliveryRequestedIntegrationEvent
            {
                AutomationId = Guid.Empty,
                RunId = Guid.Empty,
                ActionId = reminder.Id.Value,
                RecipientUserId = reminder.MemberId.Value,
                Audience = AutomationNotificationKeys.ReminderAudience,
                AutomationName = "Reminder",
                Summary = reminder.SubjectTitle,
                SubjectType = reminder.SubjectKind,
                SubjectId = reminder.SubjectId.ToString("D"),
                SubjectTitle = reminder.SubjectTitle,
                SubjectMoment = reminder.SubjectMoment,
                OccurredAt = now,

                // A reminder has no run to settle, so no receipt is asked for. Its own five
                // states are the observable thing, and they are on the row.
                RequiresSettlementReceipt = false
            },
            cancellationToken);

        // Kept together, so a reminder is asked for once or not at all.
        reminder.MarkSent(now);
        await reminders.SaveChangesAsync(cancellationToken);
    }

    private static async Task RecordReminderFailureAsync(
        IServiceProvider services, AutomationReminderId id, CancellationToken cancellationToken)
    {
        var reminders = services.GetRequiredService<IAutomationReminderRepository>();
        var reminder = await reminders.GetAsync(id, cancellationToken);

        if (reminder is not null && IsDue(reminder, services.GetRequiredService<IClock>().UtcNow))
        {
            reminder.MarkFailed("The platform could not send this reminder.");
            await reminders.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>What <c>ListDueAsync</c> asks of a row, asked of one that was read again.</summary>
    private static bool IsDue(AutomationReminder reminder, DateTimeOffset now) =>
        reminder.State == AutomationReminderState.Scheduled && reminder.ScheduledFor <= now;

    /// <summary>
    /// Times out runs whose settlement never arrived.
    /// <para>
    /// A run that published a notification request and never heard back would otherwise sit
    /// <c>Running</c> for ever, and a member reading history would see an automation permanently
    /// mid-flight. Timed out rather than failed, because the notification may well have been delivered
    /// — what is missing is the answer, not the delivery, and the two read differently to a member.
    /// </para>
    /// </summary>
    private async Task SweepStaleRunsAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var cutoff = services.GetRequiredService<IClock>().UtcNow
            .AddMinutes(-_options.Value.RunTimeoutMinutes);

        var stale = await services.GetRequiredService<IAutomationRunRepository>()
            .ListStaleRunningAsync(cutoff, _options.Value.SweepBatchSize, cancellationToken);

        foreach (var run in stale)
        {
            // Nothing is counted when this fails: the run is still open, so the next sweep finds it again.
            await TryAsync(
                row => TimeOutRunAsync(row, run.Id, cancellationToken),
                exception => _logger.LogError(
                    exception, "Run {RunId} could not be timed out.", run.Id.Value),
                cancellationToken);
        }
    }

    private static async Task TimeOutRunAsync(
        IServiceProvider services, AutomationRunId id, CancellationToken cancellationToken)
    {
        var runs = services.GetRequiredService<IAutomationRunRepository>();
        var now = services.GetRequiredService<IClock>().UtcNow;

        var run = await runs.GetWithOutcomesAsync(id, cancellationToken);

        // Its answer arrived after all since the list was read.
        if (run is not { Status: AutomationRunStatus.Running })
        {
            return;
        }

        run.Fail(
            AutomationFailureKind.Timeout,
            "The platform did not hear back about this in time.",
            "Check your notification settings, or run it again.",
            now);

        // B24: a timed-out run is a finished run, and before this it was the third terminal path
        // that counted nothing, moved no counter and announced nothing. The reporter's claim is
        // what makes this safe beside a settlement receipt that arrives at the same moment —
        // whichever gets there first reports, and the other finds the run already claimed.
        await services.GetRequiredService<AutomationRunReporter>()
            .ReportAsync(run, automation: null, now, cancellationToken);

        await runs.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Applies the retention horizon.
    /// <para>
    /// Finite and stated, because an execution log over a wallet or a location trigger is a history of
    /// somebody's money and movements. Runs older than the horizon go, and their outcomes go with them
    /// through the cascade.
    /// </para>
    /// </summary>
    private async Task SweepRetentionAsync(
        IServiceProvider services, CancellationToken cancellationToken)
    {
        var runs = services.GetRequiredService<IAutomationRunRepository>();
        var clock = services.GetRequiredService<IClock>();

        var now = clock.UtcNow;
        var cutoff = now.AddDays(-_options.Value.RunRetentionDays);
        var deleted = await runs.DeleteOlderThanAsync(cutoff, cancellationToken);

        if (deleted > 0)
        {
            _logger.LogInformation(
                "AutomationDefinition retention removed {Count} runs older than {Cutoff:o}.", deleted, cutoff);
        }

        // Settled horizon rows, on their own shorter horizon. Working state rather than history: the
        // run a horizon produced is the durable record, and this table would otherwise grow by one row
        // per published job, listing, reservation and viewing for ever.
        var horizons = services.GetRequiredService<IAutomationSubjectHorizonRepository>();
        var horizonCutoff = now.AddDays(-_options.Value.SubjectHorizonRetentionDays);
        var settled = await horizons.DeleteSettledOlderThanAsync(horizonCutoff, cancellationToken);

        if (settled > 0)
        {
            _logger.LogInformation(
                "AutomationDefinition retention removed {Count} settled subject horizons older than "
                + "{Cutoff:o}.", settled, horizonCutoff);
        }
    }
}
