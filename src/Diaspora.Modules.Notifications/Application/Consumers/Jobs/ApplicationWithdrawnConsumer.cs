using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Jobs;

/// <summary>
/// A candidate withdrew (22 Dec 2026).
/// <para>
/// The employer is told: it is the one way out of a hiring process that nobody at the employer caused, and until
/// now they found out by opening the list. The message names the job and not the candidate, whose application is
/// on the screen it opens, and who may be leaving because they asked to be forgotten.
/// </para>
/// </summary>
public sealed class ApplicationWithdrawnConsumer : ModuleEventConsumer<ApplicationWithdrawnIntegrationEvent>
{
    public ApplicationWithdrawnConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Jobs";

    protected override IEnumerable<NotificationTrigger> Translate(
        ApplicationWithdrawnIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // One published before 22 Dec 2026 does not say which job it was, and a message that cannot is no use.
        if (integrationEvent.EmployerUserId is not { } employer || integrationEvent.JobTitle is not { } title)
        {
            yield break;
        }

        var values = Values();
        values["jobTitle"] = title;

        yield return Trigger(
            UserId.From(employer),
            "employer",
            integrationEvent.WithdrawnAt,
            values,
            subjectType: "application",
            subjectId: integrationEvent.ApplicationId.ToString());
    }
}
