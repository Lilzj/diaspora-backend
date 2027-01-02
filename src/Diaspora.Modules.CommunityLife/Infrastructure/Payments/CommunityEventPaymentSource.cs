using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Infrastructure.Payments;

/// <summary>
/// An event, as a payment for it sees it (1 Jan 2027). What is paid is the entry, once by each person, for everybody they
/// said they are bringing.
/// <para>
/// <b>A place comes first.</b> Whoever is going has one, and the event counts them, so nobody pays for a place that is not
/// there. An event that takes no answers has no places to count.
/// </para>
/// <para>
/// <b>An organization's event is paid to the organization</b>, whoever made the event for it, and while it may take money.
/// </para>
/// </summary>
public sealed class CommunityEventPaymentSource : IPayableSubjectSource
{
    private readonly ICommunityEventRepository _events;
    private readonly IEventRsvpRepository _rsvps;
    private readonly IOrganizationDirectory _organizations;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IClock _clock;

    public CommunityEventPaymentSource(
        ICommunityEventRepository events,
        IEventRsvpRepository rsvps,
        IOrganizationDirectory organizations,
        CommunityLifeAuthorizationService authorization,
        IClock clock)
    {
        _events = events;
        _rsvps = rsvps;
        _organizations = organizations;
        _authorization = authorization;
        _clock = clock;
    }

    public string SubjectType => PayableSubjectTypes.Event;

    public async Task<PayableSubject?> DescribeAsync(Guid subjectId, CancellationToken cancellationToken = default)
    {
        if (await _events.GetAsync(CommunityEventId.From(subjectId), cancellationToken) is not { IsDeleted: false } found
            || (await _authorization.RequireEventReadAsync(found, cancellationToken)).IsFailure)
        {
            return null;
        }

        var answer = _authorization.CallerId is { } caller
            ? await _rsvps.FindAsync(found.Id, caller, cancellationToken)
            : null;

        var mayBePaid = found.OrganizationId is not { } organization
            || await _organizations.FindAsync(organization.Value, cancellationToken) is { AcceptsPayments: true };

        var people = answer is { HoldsCapacity: true } ? answer.PartySize : 1;

        return new PayableSubject(
            found.OrganizerUserId.Value,
            people == 1 ? $"Entry to {found.Title.Value}" : $"Entry to {found.Title.Value} for {people}",
            PriceOf(found, people),
            StandingOf(found, answer, mayBePaid))
        {
            PayeeOrganizationId = found.OrganizationId?.Value,
            OncePerPayer = true
        };
    }

    public Task<Result> SettleAsync(SubjectPayment payment, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Success());

    private static PayablePrice? PriceOf(CommunityEvent found, int people) =>
        found.Audience is { EntryPrice: { } price, EntryCurrency: { } currency }
            ? new PayablePrice(price * people, currency)
            : null;

    private PayableStanding StandingOf(CommunityEvent found, EventRsvp? answer, bool mayBePaid)
    {
        if (found.Status is EventStatus.Completed or EventStatus.Cancelled or EventStatus.Archived
            || found.Schedule.HasEnded(_clock.UtcNow))
        {
            return PayableStanding.Over;
        }

        if (!EventStatusTransitions.IsDiscoverable(found.Status)
            || found.ModerationState is not (CommunityLifeModerationState.Clear or CommunityLifeModerationState.Flagged)
            || !mayBePaid)
        {
            return PayableStanding.NotNow;
        }

        return !found.RequiresRsvp || answer is { HoldsCapacity: true }
            ? PayableStanding.Open
            : PayableStanding.PlaceFirst;
    }
}
