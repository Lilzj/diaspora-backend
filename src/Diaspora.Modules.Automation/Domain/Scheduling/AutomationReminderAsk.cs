using Diaspora.Modules.Automation.Domain.Identifiers;

namespace Diaspora.Modules.Automation.Domain.Scheduling;

/// <summary>
/// One time that a member's own automation asked for a reminder.
/// <para>
/// <b>It comes from the run history, because the reminder itself does not say.</b> A reminder that a member
/// set by hand looks the same, and two automations can ask for the same one. A run names the reminder that it
/// set, or that it found set already.
/// </para>
/// </summary>
/// <param name="ReminderId">The reminder it asked for.</param>
/// <param name="AutomationId">Which automation. It may be deleted by now.</param>
/// <param name="IsOn">Whether that automation is switched on.</param>
/// <param name="SetIt">False when the reminder was there already, set by the member or by another automation.</param>
/// <param name="AskedAt">When the thing it ran for happened, such as the answer to an event.</param>
public sealed record AutomationReminderAsk(
    AutomationReminderId ReminderId,
    AutomationId AutomationId,
    bool IsOn,
    bool SetIt,
    DateTimeOffset AskedAt);
