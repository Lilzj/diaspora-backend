using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Jobs;

/// <summary>
/// An interview was called off (22 Dec 2026).
/// <para>
/// <b>The other side is told, and nobody else.</b> Whoever called it off knows; the one who does not is the one
/// who would travel to it, or sit waiting for a candidate.
/// </para>
/// <para>
/// <b>The reminder goes first.</b> It was written when the interview was booked and waits for the day before.
/// Left alone, it would tell the candidate that an interview they had been told was off is tomorrow.
/// </para>
/// </summary>
public sealed class InterviewCancelledConsumer : ModuleEventConsumer<InterviewCancelledIntegrationEvent>
{
    public InterviewCancelledConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Jobs";

    protected override async Task HandleAsync(
        InterviewCancelledIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.CandidateUserId is { } candidate)
        {
            await CallOffAsync(
                UserId.From(candidate), "interview", integrationEvent.InterviewId.ToString(), cancellationToken);
        }

        await base.HandleAsync(integrationEvent, cancellationToken);
    }

    protected override IEnumerable<NotificationTrigger> Translate(
        InterviewCancelledIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // One whose time has passed keeps nobody from anything: calling it off only tidies the record.
        if (integrationEvent.ScheduledAt <= integrationEvent.CancelledAt)
        {
            yield break;
        }

        var recipient = integrationEvent.CancelledByCandidate
            ? integrationEvent.EmployerUserId
            : integrationEvent.CandidateUserId;

        if (recipient is not { } member)
        {
            yield break;
        }

        var values = Values();
        values["jobTitle"] = integrationEvent.JobTitle;
        values["scheduledAt"] = integrationEvent.ScheduledAt;

        yield return Trigger(
            UserId.From(member),
            integrationEvent.CancelledByCandidate ? "employer" : "candidate",
            integrationEvent.CancelledAt,
            values,
            subjectType: "interview",
            subjectId: integrationEvent.InterviewId.ToString(),
            subjectMoment: integrationEvent.ScheduledAt);
    }
}
