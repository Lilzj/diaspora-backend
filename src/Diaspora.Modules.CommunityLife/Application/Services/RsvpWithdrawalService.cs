using Diaspora.Modules.CommunityLife.Domain.Analytics;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Withdrawing a member from an event, and giving the place to whoever was waiting for it. For the member
/// who changes their mind and for the erasure of a member's account (22 Dec 2026).
/// <para>
/// <b>The waiting list is promoted with the withdrawal, in whatever save the caller makes.</b> A place that
/// is free for the length of a separate request is a place two people can be told they have, and the second
/// of them finds out at the door.
/// </para>
/// <para>
/// <b>Promoted in creation order, and that ordering is the feature.</b> Promoting whoever the database
/// happened to return first would make a waiting list a lottery, which is exactly what a waiting list
/// exists not to be.
/// </para>
/// <para>
/// <b>Only whole parties are promoted.</b> A family of four is not split across a queue to fill a gap of
/// two; the next entry that fits is taken, and one that does not stays where it is rather than being
/// partially admitted.
/// </para>
/// <para>
/// <b>And only while there is still an event to come to (22 Dec 2026).</b> A response can outlive its event:
/// the sweep settles attendance hours after the end, and calling a series off releases nobody. An erasure
/// reaches every response a member ever made, and telling somebody they are off the waiting list for last
/// week's dinner would be the platform's mistake, not good news.
/// </para>
/// </summary>
public sealed class RsvpWithdrawalService
{
    private const int PromotionScanSize = 50;

    private readonly ICommunityEventRepository _events;
    private readonly IEventRsvpRepository _rsvps;
    private readonly IEventAnalyticsRepository _analytics;
    private readonly IOptions<CommunityLifeOptions> _options;
    private readonly IGuidGenerator _guids;

    public RsvpWithdrawalService(
        ICommunityEventRepository events,
        IEventRsvpRepository rsvps,
        IEventAnalyticsRepository analytics,
        IOptions<CommunityLifeOptions> options,
        IGuidGenerator guids)
    {
        _events = events;
        _rsvps = rsvps;
        _analytics = analytics;
        _options = options;
        _guids = guids;
    }

    /// <summary>
    /// Withdraws one response, records it, and promotes from the waiting list into the places it held.
    /// Stages only; the caller saves. Fails where the response's own rules refuse, a check-in for one.
    /// </summary>
    public async Task<Result> WithdrawAsync(
        EventRsvp rsvp, string? reason, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        var heldPlaces = rsvp.HeldPlaces;

        var withdrawn = rsvp.Withdraw(_guids.NewSequentialGuid(), now, reason);

        if (withdrawn.IsFailure)
        {
            return withdrawn;
        }

        _rsvps.Update(rsvp);

        var analytics = await _analytics.FindByEventAsync(rsvp.EventId, cancellationToken);

        analytics?.RecordResponse(now, cancelled: 1);

        if (heldPlaces > 0)
        {
            await PromoteAsync(rsvp, heldPlaces, now, cancellationToken);
        }

        return withdrawn;
    }

    /// <summary>
    /// Fills the freed places from the waiting list, oldest first.
    /// <para>
    /// The freed count is passed in rather than re-read: the release above has not been flushed yet,
    /// so the event's counters still show the old figure. Working from what was actually released is
    /// what makes this correct without a second round trip.
    /// </para>
    /// </summary>
    private async Task PromoteAsync(
        EventRsvp withdrawn, int freedPlaces, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!_options.Value.EnableWaitlist)
        {
            return;
        }

        var communityEvent = await _events.GetAsync(withdrawn.EventId, cancellationToken);

        if (communityEvent?.Capacity.Maximum is null
            || !EventStatusTransitions.AcceptsRsvp(communityEvent.Status)
            || communityEvent.Schedule.HasEnded(now))
        {
            return;
        }

        var waiting = await _rsvps.FindWaitlistAsync(
            withdrawn.EventId, PromotionScanSize, cancellationToken);

        var remaining = freedPlaces;

        foreach (var candidate in waiting)
        {
            if (remaining <= 0)
            {
                return;
            }

            // Whole parties only. See the class summary.
            if (candidate.PartySize > remaining)
            {
                continue;
            }

            var promoted = candidate.Promote(_guids.NewSequentialGuid(), now);

            if (promoted.IsFailure)
            {
                continue;
            }

            _rsvps.Update(candidate);
            remaining -= candidate.PartySize;
        }
    }
}
