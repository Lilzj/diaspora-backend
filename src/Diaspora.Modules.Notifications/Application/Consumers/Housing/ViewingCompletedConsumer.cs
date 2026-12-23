using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Application.Consumers.Housing;

/// <summary>
/// A viewing ended, and one that was called off is news to somebody (22 Dec 2026).
/// <para>
/// <b>The other side is told, and nobody else.</b> Whoever called it off knows; the one who does not is the one
/// who would travel to it, or wait at the door. The other endings tell nobody: both sides were there, or one of
/// them recorded that the other was not, or time ran out on a request nobody answered.
/// </para>
/// <para>
/// <b>A request nobody had agreed to is not a viewing that is off</b>, so the two are worded apart: nobody was
/// going anywhere, and what the seeker learns is the answer. When the landlord closed their account it was no
/// answer either, and they are told that instead.
/// </para>
/// <para>
/// <b>The reminder goes first, whatever the ending.</b> It was written when the time was agreed and waits until
/// three hours before. Left alone, it would send the seeker to a home nobody will open.
/// </para>
/// </summary>
public sealed class ViewingCompletedConsumer : ModuleEventConsumer<ViewingCompletedIntegrationEvent>
{
    public ViewingCompletedConsumer(INotificationDispatcher dispatcher) : base(dispatcher) { }

    protected override string SourceModule => "Housing";

    protected override async Task HandleAsync(
        ViewingCompletedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        await CallOffAsync(
            UserId.From(integrationEvent.SeekerUserId),
            "viewing",
            integrationEvent.ViewingId.ToString(),
            cancellationToken);

        await base.HandleAsync(integrationEvent, cancellationToken);
    }

    protected override IEnumerable<NotificationTrigger> Translate(
        ViewingCompletedIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // One published before the contract named the home cannot say which it was, or who ended it.
        if (!string.Equals(integrationEvent.Outcome, "Cancelled", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(integrationEvent.ListingTitle))
        {
            yield break;
        }

        // One whose time has passed keeps nobody from anything: calling it off only tidies the record.
        if (integrationEvent.ScheduledFor is { } agreed && agreed <= integrationEvent.CompletedAt)
        {
            yield break;
        }

        if (WhoIsTold(integrationEvent) is not (var member, var audience))
        {
            yield break;
        }

        var values = Values();
        values["listingTitle"] = integrationEvent.ListingTitle;
        values["scheduledFor"] = integrationEvent.ScheduledFor;
        values["listingId"] = integrationEvent.ListingId;

        yield return Trigger(
            UserId.From(member),
            audience,
            integrationEvent.CompletedAt,
            values,
            subjectType: "viewing",
            subjectId: integrationEvent.ViewingId.ToString(),
            subjectMoment: integrationEvent.ScheduledFor);
    }

    /// <summary>The side that did not call it off, and the audience whose rule words it for them.</summary>
    private static (Guid Member, string Audience)? WhoIsTold(ViewingCompletedIntegrationEvent integrationEvent)
    {
        var wasAgreed = integrationEvent.ScheduledFor is not null;

        if (integrationEvent.CancelledBy == integrationEvent.SeekerUserId)
        {
            return integrationEvent.LandlordUserId is { } landlord
                ? (landlord, wasAgreed ? "landlord" : "landlord-request")
                : null;
        }

        if (integrationEvent.LandlordClosed)
        {
            return (integrationEvent.SeekerUserId, wasAgreed ? "seeker" : "seeker-request-landlord-closed");
        }

        return integrationEvent.CancelledBy is not null
            ? (integrationEvent.SeekerUserId, wasAgreed ? "seeker" : "seeker-request")
            : null;
    }
}
