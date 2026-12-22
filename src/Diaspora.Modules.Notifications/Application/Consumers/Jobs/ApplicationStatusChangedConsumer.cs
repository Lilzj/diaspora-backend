using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Jobs;

/// <summary>
/// An application moved through the hiring workflow (22 Dec 2026).
/// <para>
/// <b>Only one of those moves sends anything: the employer itself closed.</b> Nobody is left to answer the
/// application, and the candidate would wait for a reply that cannot come.
/// </para>
/// <para>
/// <b>An ordinary rejection sends nothing, on purpose.</b> The candidate finds it in their own list. Whether the
/// platform should tell somebody that they were turned down, and when, is a decision about the product that has
/// not been made; it is made here when it is, by yielding a trigger for it.
/// </para>
/// </summary>
public sealed class ApplicationStatusChangedConsumer
    : ModuleEventConsumer<ApplicationStatusChangedIntegrationEvent>
{
    public ApplicationStatusChangedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Jobs";

    protected override IEnumerable<NotificationTrigger> Translate(
        ApplicationStatusChangedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.EmployerClosed || integrationEvent.CandidateUserId is not { } candidate)
        {
            yield break;
        }

        var values = Values();
        values["jobTitle"] = integrationEvent.JobTitle;

        yield return Trigger(
            UserId.From(candidate),
            "candidate",
            integrationEvent.ChangedAt,
            values,
            subjectType: "application",
            subjectId: integrationEvent.ApplicationId.ToString());
    }
}
