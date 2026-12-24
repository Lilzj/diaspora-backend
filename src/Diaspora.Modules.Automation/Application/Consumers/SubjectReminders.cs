using Diaspora.Modules.Automation.Domain.Repositories;

namespace Diaspora.Modules.Automation.Application.Consumers;

/// <summary>
/// The reminders that members wait for on one subject, when its date moves or there is nothing left to be
/// reminded of.
/// </summary>
internal static class SubjectReminders
{
    /// <summary>
    /// Each goes as long before the new date as it went before the old one.
    /// <para>
    /// One whose time has gone by then is cancelled rather than sent: a "starts in an hour" that arrives after it
    /// started is worse than silence, and the member can see that it was cancelled. One that goes by this date
    /// already is left alone, so an edit that changes something else does not take it back while it waits for the
    /// next sweep.
    /// </para>
    /// </summary>
    public static async Task MovePendingAsync(
        this IAutomationReminderRepository reminders,
        Guid subjectId,
        DateTimeOffset moment,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reminders);

        var pending = await reminders.ListPendingBySubjectAsync(subjectId, cancellationToken);
        var moved = pending.Where(reminder => reminder.SubjectMoment != moment).ToList();

        if (moved.Count == 0)
        {
            return;
        }

        foreach (var reminder in moved)
        {
            var dueAt = moment.AddMinutes(-reminder.OffsetMinutes);

            if (dueAt <= now)
            {
                reminder.Cancel();
                continue;
            }

            reminder.Reschedule(moment, dueAt);
        }

        await reminders.SaveChangesAsync(cancellationToken);
    }

    public static async Task CancelPendingAsync(
        this IAutomationReminderRepository reminders, Guid subjectId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reminders);

        var pending = await reminders.ListPendingBySubjectAsync(subjectId, cancellationToken);

        if (pending.Count == 0)
        {
            return;
        }

        foreach (var reminder in pending)
        {
            reminder.Cancel();
        }

        await reminders.SaveChangesAsync(cancellationToken);
    }
}
