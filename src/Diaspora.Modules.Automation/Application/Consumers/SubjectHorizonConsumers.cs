using System.Globalization;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Modules.Automation.Application.Engine;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Catalog;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Automation.Application.Consumers;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// FRONTEND-PHASE18-GAP-010 · GAP-011 · GAP-012 — the four scheduled projections over somebody
// else's date. W12-GAP-002 · 003 · 004 · 005.
//
// Wave 11 recorded all four as owning-module responsibilities: "Jobs publishes no closing horizon",
// "Marketplace publishes no expiry horizon", "Marketplace publishes no reservation end horizon",
// "Housing publishes no viewing appointment". Every one of those was assembled from the frontend
// register's "Backend event required" column rather than from the contracts assembly, and every one
// is wrong against the code:
//
//   JobPublishedIntegrationEvent.ClosingAt        — "When applications stop."
//   ListingPublishedIntegrationEvent.ExpiresAt
//   ListingReservedIntegrationEvent.ExpiresAt
//   ViewingScheduledIntegrationEvent.ScheduledFor — published by HousingIntegrationEventRelay
//
// So none of the four needs an owning-module change. Each consumer reads a date that is already on
// the wire and asks the horizon store to come back before it.
//
// **The cancellation half is as important as the arming half.** A job closed early, a listing sold
// or was archived, a reservation was cancelled, a viewing was completed or called off — each of
// those is also a published fact, and a horizon that is not cancelled reminds a member about
// something that is no longer going to happen. Every arming consumer has a cancelling twin.
//
// **Three of them are not in this file, and the guardrail is why.** `JobPublished`,
// `ListingPublished` and `ListingSold` already had a consumer in this module — the saved-search
// matchers — and `No_module_consumes_one_integration_event_twice` reports a second. It is right to:
// two settlement owners inside one module for one at-least-once fact is two things happening twice
// on a redelivery. Arming a horizon from those three contracts therefore happens inside the consumer
// that already owns them, in `PublicationConsumers.cs`, and the entries here are the contracts this
// module had no consumer for.
// ════════════════════════════════════════════════════════════════════════════════════════════════

/// <summary>
/// The shape the horizon consumers share.
/// <para>
/// Not derived from <see cref="AutomationEventConsumer{T}"/>: these produce no trigger context at
/// consumption time. They write a row, and the context is built at due time by the sweeper — which is
/// the whole reason one publication does not become one row per watcher.
/// </para>
/// </summary>
public abstract class SubjectHorizonConsumer<TIntegrationEvent>
    : IntegrationEventHandler<TIntegrationEvent>
    where TIntegrationEvent : IIntegrationEvent
{
    protected SubjectHorizonConsumer(AutomationSubjectHorizonService horizons) => Horizons = horizons;

    protected AutomationSubjectHorizonService Horizons { get; }

    protected static Dictionary<string, string?> Values() => AutomationTriggerContext.NewValues();

    protected static IReadOnlyList<Guid> Owners(params Guid?[] candidates) =>
        [.. candidates
            .Where(id => id is { } value && value != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct()];
}

/// <summary>
/// The shape of those that hear of something that is not there any more.
/// <para>
/// <b>Two stores speak of a subject, and both fall silent (24 Dec 2026).</b> The horizon is what everybody who
/// watches is told, and a reminder is what one member asked for. While each consumer had to think of both, most
/// thought of the horizon alone, and members were reminded of viewings that had been called off.
/// </para>
/// </summary>
public abstract class SubjectGoneConsumer<TIntegrationEvent> : SubjectHorizonConsumer<TIntegrationEvent>
    where TIntegrationEvent : IIntegrationEvent
{
    private readonly IAutomationReminderRepository _reminders;

    protected SubjectGoneConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons) => _reminders = reminders;

    protected async Task ForgetAsync(Guid subjectId, string reason, CancellationToken cancellationToken)
    {
        await Horizons.CancelForSubjectAsync(subjectId, reason, cancellationToken);
        await _reminders.CancelPendingAsync(subjectId, cancellationToken);
    }
}

// ── Jobs ────────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// The <c>job.closingSoon</c> horizon, which a publication arms and an edit moves. Written once, so that a
/// posting is remembered in the same words by both. Both say that people can find it and apply, so it is
/// remembered again after it was hidden, closed or removed.
/// </summary>
internal static class JobClosingHorizon
{
    /// <summary>
    /// The owner set is empty, which is everybody, so this is for a posting that everybody may find. See
    /// <see cref="JobPublishedAutomationConsumer"/>.
    /// </summary>
    public static Task ArmJobClosingAsync(
        this AutomationSubjectHorizonService horizons,
        Guid jobId,
        string title,
        DateTimeOffset closingAt,
        string? countryCode,
        string? categoryKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(horizons);

        var values = AutomationTriggerContext.NewValues();
        values["country"] = countryCode;
        values["category"] = categoryKey;

        return horizons.ArmAsync(
            "job.closingSoon",
            AutomationSubjectKinds.Job,
            jobId,
            title,
            closingAt,
            null,
            [],
            values,
            $"{title} is about to stop taking applications.",
            bringBack: true,
            cancellationToken);
    }
}

/// <summary>A posting closed. Whatever the horizon said, there is nothing left to warn about.</summary>
public sealed class JobClosedHorizonConsumer
    : SubjectGoneConsumer<JobClosedIntegrationEvent>
{
    public JobClosedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        JobClosedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(integrationEvent.JobId, "The posting closed.", cancellationToken);
    }
}

/// <summary>
/// A posting was removed — 24 Dec 2026. One that is still open can be, and then this is the only message that
/// says it is gone.
/// </summary>
public sealed class JobArchivedHorizonConsumer
    : SubjectGoneConsumer<JobArchivedIntegrationEvent>
{
    public JobArchivedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        JobArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(integrationEvent.JobId, "The posting was removed.", cancellationToken);
    }
}

/// <summary>
/// A posting was edited.
/// <para>
/// <b>One that people can no longer find is forgotten — 23 Dec 2026.</b> Staff hid it, or its employer keeps it
/// for people with the link. The <c>job.closingSoon</c> horizon speaks to anybody watching, as the one for an
/// event does, so it goes for the reason <see cref="EventArchivedHorizonConsumer"/> gives, until they can find the
/// posting again.
/// </para>
/// <para>
/// <b>One that they can is remembered as it is now — 24 Dec 2026.</b> Moving the work of a simple job moves its
/// closing date with it, and people were told of the date it had before. A member's own reminders move too. Those
/// stay when the posting is hidden, as they do for an event.
/// </para>
/// </summary>
public sealed class JobUpdatedHorizonConsumer
    : SubjectHorizonConsumer<JobUpdatedIntegrationEvent>
{
    private readonly IAutomationReminderRepository _reminders;
    private readonly IClock _clock;

    public JobUpdatedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders, IClock clock)
        : base(horizons)
    {
        _reminders = reminders;
        _clock = clock;
    }

    protected override async Task HandleAsync(
        JobUpdatedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.IsListedPublicly is false)
        {
            await Horizons.CancelForSubjectAsync(
                integrationEvent.JobId, "The posting is no longer shown.", cancellationToken);

            return;
        }

        if (integrationEvent.Title is not { } title || integrationEvent.IsOpen is false)
        {
            // The message is from before 24 Dec 2026 and does not say. Or the posting is filled: its employer can
            // still edit it, and there is nothing left to warn about.
            return;
        }

        if (integrationEvent.ClosingAt is not { } closingAt)
        {
            await Horizons.CancelForSubjectAsync(
                integrationEvent.JobId, "The posting has no closing date any more.", cancellationToken);

            await _reminders.CancelPendingAsync(integrationEvent.JobId, cancellationToken);

            return;
        }

        await Horizons.ArmJobClosingAsync(
            integrationEvent.JobId,
            title,
            closingAt,
            integrationEvent.CountryCode,
            integrationEvent.CategoryKey,
            cancellationToken);

        await _reminders.BringBackAsync(
            integrationEvent.JobId, closingAt, null, [], _clock.UtcNow, cancellationToken);
    }
}

// ── Events ──────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// An event left circulation — archived, deleted, hidden or suspended by a moderator, or taken back
/// to draft — 21 Oct 2026.
/// <para>
/// <b>The <c>event.startingSoon</c> horizon had no cancelling twin for any of these.</b> Cancellation
/// and a move into the past were handled; an event hidden by a moderator, or unpublished by its
/// organiser, kept a horizon armed for anybody watching and would have announced it on the day.
/// </para>
/// <para>
/// <b>A member's own reminder goes when its host took the event away (24 Dec 2026).</b> While staff look at one,
/// it is still going to happen as far as anybody knows, so the reminders of those who mean to go stay.
/// </para>
/// </summary>
public sealed class EventArchivedHorizonConsumer
    : SubjectGoneConsumer<EventArchivedIntegrationEvent>
{
    private const string Reason = "The event is no longer shown.";

    public EventArchivedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        EventArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // The others are "Hidden" and "Suspended", which staff do and can undo.
        return integrationEvent.CurrentState is "Archived" or "Deleted" or "Draft"
            ? ForgetAsync(integrationEvent.CommunityEventId, Reason, cancellationToken)
            : Horizons.CancelForSubjectAsync(integrationEvent.CommunityEventId, Reason, cancellationToken);
    }
}

// ── Marketplace ─────────────────────────────────────────────────────────────────────────────────

/// <summary>A listing was archived or expired. Same cancellation.</summary>
public sealed class ListingArchivedHorizonConsumer
    : SubjectGoneConsumer<ListingArchivedIntegrationEvent>
{
    public ListingArchivedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        ListingArchivedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(
            integrationEvent.ListingId, "The listing is no longer shown.", cancellationToken);
    }
}

/// <summary>
/// A listing was removed by its seller — 24 Dec 2026. No other message says so, and they were told that a listing
/// they had removed was about to expire.
/// </summary>
public sealed class ListingDeletedHorizonConsumer
    : SubjectGoneConsumer<ListingDeletedIntegrationEvent>
{
    public ListingDeletedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        ListingDeletedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(integrationEvent.ListingId, "The listing was removed.", cancellationToken);
    }
}

/// <summary>
/// A reservation was taken with a hold that ends.
/// <para>
/// The subject is the <b>reservation</b> rather than the listing, because that is what ends — and
/// because a listing may carry several reservations, and a horizon keyed on the listing would let the
/// second overwrite the first.
/// </para>
/// </summary>
public sealed class ReservationEndingHorizonConsumer
    : SubjectHorizonConsumer<ListingReservedIntegrationEvent>
{
    public ReservationEndingHorizonConsumer(AutomationSubjectHorizonService horizons)
        : base(horizons) { }

    protected override Task HandleAsync(
        ListingReservedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.ExpiresAt is not { } expiresAt)
        {
            return Task.CompletedTask;
        }

        var values = Values();
        values["listingStatus"] = "reserved";

        return Horizons.ArmAsync(
            "listing.reservationEnding",
            AutomationSubjectKinds.Reservation,
            integrationEvent.ReservationId,
            "A reservation on one of your listings",
            expiresAt,
            null,

            // The seller, as the profile and the member. The buyer's identity is never carried into an
            // automation about the seller's own listing — Wave 11's offer consumer records the same
            // rule.
            Owners(integrationEvent.SellerId, integrationEvent.SellerUserId),
            values,
            "A reservation on one of your listings is about to run out.",
            bringBack: false,
            cancellationToken);
    }
}

/// <summary>A reservation ended early.</summary>
public sealed class ReservationCancelledHorizonConsumer
    : SubjectGoneConsumer<global::Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent>
{
    public ReservationCancelledHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        global::Diaspora.Contracts.Marketplace.V1.Events.ReservationCancelledIntegrationEvent integrationEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(integrationEvent.ReservationId, "The reservation ended.", cancellationToken);
    }
}

// ── Housing ─────────────────────────────────────────────────────────────────────────────────────

/// <summary>
/// A viewing was agreed.
/// <para>
/// <b>The seeker is who this concerns</b> — the frontend says "I have a viewing coming up" and scopes
/// it to <c>user</c>. The landlord is not named: they arranged it, and an automation reminding them of
/// every viewing on their own diary is a different feature nobody asked for.
/// </para>
/// <para>
/// The contract carries no address and this carries none either. A viewing reminder says a viewing is
/// coming; where it is stays behind the disclosure decision Housing makes with a viewer identity
/// attached, which is the rule <c>ViewingScheduledIntegrationEvent</c>'s own summary states.
/// </para>
/// </summary>
public sealed class ViewingReminderHorizonConsumer
    : SubjectHorizonConsumer<ViewingScheduledIntegrationEvent>
{
    public ViewingReminderHorizonConsumer(AutomationSubjectHorizonService horizons) : base(horizons) { }

    protected override Task HandleAsync(
        ViewingScheduledIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var values = Values();
        values["eventType"] = integrationEvent.IsVirtual ? "virtual" : "inPerson";
        values["dayOfWeek"] = ((int)integrationEvent.ScheduledFor.DayOfWeek)
            .ToString(CultureInfo.InvariantCulture);
        values["timeOfDay"] = integrationEvent.ScheduledFor.ToString(
            "HH:mm", CultureInfo.InvariantCulture);

        return Horizons.ArmAsync(
            "housing.viewingReminder",
            AutomationSubjectKinds.Viewing,
            integrationEvent.ViewingId,
            integrationEvent.IsVirtual ? "A virtual viewing" : "A viewing",
            integrationEvent.ScheduledFor,
            null,
            Owners(integrationEvent.SeekerUserId),
            values,
            "You have a viewing coming up.",
            bringBack: false,
            cancellationToken);
    }
}

/// <summary>A viewing happened, or was called off. Nothing left to remind about.</summary>
public sealed class ViewingCompletedHorizonConsumer
    : SubjectGoneConsumer<ViewingCompletedIntegrationEvent>
{
    public ViewingCompletedHorizonConsumer(
        AutomationSubjectHorizonService horizons, IAutomationReminderRepository reminders)
        : base(horizons, reminders) { }

    protected override Task HandleAsync(
        ViewingCompletedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return ForgetAsync(integrationEvent.ViewingId, "The viewing is over.", cancellationToken);
    }
}
