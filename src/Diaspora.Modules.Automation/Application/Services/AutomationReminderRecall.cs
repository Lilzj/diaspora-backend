using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Automation.Application.Services;

/// <summary>
/// Takes back the reminders that a member's automations set, once there is no reason for them any more.
/// <para>
/// <b>Such a reminder lasts as long as the two things behind it.</b> One is the answer: they said they are
/// going, and now they are not. The other is the automation: they switched it off or deleted it, and a
/// reminder that came all the same would say that switching it off does nothing.
/// </para>
/// <para>
/// <b>One that they set by hand is their own and stays.</b> It never asked whether they are going, and no
/// automation has a say in it.
/// </para>
/// <para>
/// Nothing is saved here. The caller does that, so that an automation and its reminders go together.
/// </para>
/// </summary>
public sealed class AutomationReminderRecall
{
    private readonly IAutomationReminderRepository _reminders;

    public AutomationReminderRecall(IAutomationReminderRepository reminders) => _reminders = reminders;

    /// <summary>
    /// Somebody who was going to an event is not going any more.
    /// <para>
    /// Messages can arrive twice, and a second time late. A reminder that was asked for after
    /// <paramref name="since"/> belongs to a newer answer, and an old message must not take it back.
    /// </para>
    /// </summary>
    public async Task NoLongerGoingAsync(
        UserId member, Guid eventId, DateTimeOffset since, CancellationToken cancellationToken = default)
    {
        var reminders = await _reminders.ListForSubjectAsync(
            member, AutomationSubjectKinds.Event, eventId, cancellationToken);

        await TakeBackAsync(
            [.. reminders.Where(reminder => reminder.IsPending)],
            asks => asks.All(ask => ask.AskedAt <= since),
            cancellationToken);
    }

    /// <summary>
    /// An automation was switched off or deleted. Switching it on again does not set its reminders again, and
    /// the app says so before it is switched off.
    /// <para>
    /// Somebody has one reminder of each kind for a thing, so two automations can ask for the same one. It
    /// stays while another that asked is still on.
    /// </para>
    /// </summary>
    public async Task NoLongerRunningAsync(
        AutomationDefinition automation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(automation);

        await TakeBackAsync(
            await _reminders.ListPendingForMemberAsync(automation.RunsAs(), cancellationToken),
            asks => asks.Any(ask => ask.AutomationId == automation.Id)
                    && !asks.Any(ask => ask.IsOn && ask.AutomationId != automation.Id),
            cancellationToken);
    }

    private async Task TakeBackAsync(
        IReadOnlyCollection<AutomationReminder> pending,
        Func<IReadOnlyCollection<AutomationReminderAsk>, bool> isOver,
        CancellationToken cancellationToken)
    {
        var asks = (await _reminders.ListAsksAsync(pending, cancellationToken))
            .ToLookup(ask => ask.ReminderId);

        foreach (var reminder in pending)
        {
            var asked = asks[reminder.Id].ToList();

            // One that no automation set is the member's own, though an automation may have found it set.
            if (asked.Exists(ask => ask.SetIt) && isOver(asked))
            {
                reminder.Cancel();
            }
        }
    }
}
