using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Jobs;

/// <summary>
/// An offer reached an ending (22 Dec 2026).
/// <para>
/// <b>The candidate is told when it is taken back</b>, which is nothing they did and leaves them without the job
/// they were deciding about. Not when it was a draft they were never sent, or had lapsed: neither was theirs to
/// lose. The endings they chose themselves need no message, and one that ran out was reminded of beforehand.
/// </para>
/// <para>
/// <b>Whatever the ending, the reminder to answer it goes.</b> It waits for two days before the deadline and says
/// "answer before then to keep it", to somebody who has accepted, declined or lost it.
/// </para>
/// </summary>
public sealed class OfferAnsweredConsumer : ModuleEventConsumer<OfferAnsweredIntegrationEvent>
{
    /// <summary>The one of the contract's four endings that the employer decided.</summary>
    private const string Withdrawn = "Withdrawn";

    public OfferAnsweredConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Jobs";

    protected override async Task HandleAsync(
        OfferAnsweredIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.CandidateUserId is { } candidate)
        {
            await CallOffAsync(
                UserId.From(candidate), "offer", integrationEvent.OfferId.ToString(), cancellationToken);
        }

        await base.HandleAsync(integrationEvent, cancellationToken);
    }

    protected override IEnumerable<NotificationTrigger> Translate(
        OfferAnsweredIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!integrationEvent.WasOpen
            || !string.Equals(integrationEvent.Status, Withdrawn, StringComparison.Ordinal)
            || integrationEvent.CandidateUserId is not { } candidate)
        {
            yield break;
        }

        var values = Values();
        values["jobTitle"] = integrationEvent.JobTitle;

        yield return Trigger(
            UserId.From(candidate),
            "candidate",
            integrationEvent.AnsweredAt,
            values,
            subjectType: "offer",
            subjectId: integrationEvent.OfferId.ToString());
    }
}
