using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;

namespace Diaspora.Modules.Automation.Application.Consumers;

/// <summary>
/// The reminders that members wait for on one subject, when its date moves, when there is nothing left to be
/// reminded of, and when that comes back.
/// </summary>
internal static class SubjectReminders
{
    /// <summary>
    /// The subject was changed, and has these dates now. Each goes as long before the new date as it went before the
    /// old one, or is cancelled when that has gone by: see <see cref="AutomationReminder.GoBy"/>.
    /// <para>
    /// This does not bring back what is gone. An event that was called off can still be edited.
    /// </para>
    /// </summary>
    public static Task MovePendingAsync(
        this IAutomationReminderRepository reminders,
        Guid subjectId,
        DateTimeOffset start,
        DateTimeOffset? end,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        reminders.ChangeAsync(
            subjectId,
            reminder => !reminder.HasLostSubject && reminder.GoBy(reminder.DateOf(start, end), now),
            cancellationToken);

    /// <summary>
    /// The subject is there for people to open, and has these dates. It may have been gone — 24 Dec 2026: what was
    /// cancelled for that is set again.
    /// <para>
    /// <b><paramref name="audience"/> is who may hear of it, as for a horizon</b>: empty is everybody, and null is
    /// nobody. Members can have asked while everybody could find it. A date that they do not know yet is not for
    /// them when that is over, so for them it stays gone.
    /// </para>
    /// </summary>
    public static Task BringBackAsync(
        this IAutomationReminderRepository reminders,
        Guid subjectId,
        DateTimeOffset start,
        DateTimeOffset? end,
        IReadOnlyList<Guid>? audience,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        reminders.ChangeAsync(
            subjectId,
            reminder =>
            {
                var date = reminder.DateOf(start, end);

                var mayHear = audience is { Count: 0 }
                    || audience?.Contains(reminder.MemberId.Value) == true
                    || reminder.SubjectMoment == date;

                return mayHear ? reminder.GoBy(date, now) : reminder.LoseSubject();
            },
            cancellationToken);

    /// <summary>There is nothing left to be reminded of.</summary>
    public static Task CancelPendingAsync(
        this IAutomationReminderRepository reminders, Guid subjectId, CancellationToken cancellationToken) =>
        reminders.ChangeAsync(subjectId, reminder => reminder.LoseSubject(), cancellationToken);

    private static async Task ChangeAsync(
        this IAutomationReminderRepository reminders,
        Guid subjectId,
        Func<AutomationReminder, bool> change,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reminders);

        var isChanged = false;

        foreach (var reminder in await reminders.ListOpenBySubjectAsync(subjectId, cancellationToken))
        {
            isChanged |= change(reminder);
        }

        if (isChanged)
        {
            await reminders.SaveChangesAsync(cancellationToken);
        }
    }
}
