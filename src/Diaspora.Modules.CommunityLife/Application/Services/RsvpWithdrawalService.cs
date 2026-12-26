using Diaspora.Modules.CommunityLife.Domain.Analytics;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Withdrawing a member from an event, and giving the place to whoever was waiting for it. For the member
/// who changes their mind and for the erasure of a member's account (22 Dec 2026).
/// <para>
/// <b>The waiting list is promoted with the withdrawal, in whatever save the caller makes.</b> Who gets the
/// place is <see cref="WaitlistPromotionService"/>'s.
/// </para>
/// </summary>
public sealed class RsvpWithdrawalService
{
    private readonly ICommunityEventRepository _events;
    private readonly IEventRsvpRepository _rsvps;
    private readonly IEventAnalyticsRepository _analytics;
    private readonly WaitlistPromotionService _waitlist;
    private readonly IGuidGenerator _guids;

    public RsvpWithdrawalService(
        ICommunityEventRepository events,
        IEventRsvpRepository rsvps,
        IEventAnalyticsRepository analytics,
        WaitlistPromotionService waitlist,
        IGuidGenerator guids)
    {
        _events = events;
        _rsvps = rsvps;
        _analytics = analytics;
        _waitlist = waitlist;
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

        if (heldPlaces > 0
            && await _events.GetAsync(rsvp.EventId, cancellationToken) is { } communityEvent)
        {
            await _waitlist.PromoteAsync(communityEvent, now, heldPlaces, cancellationToken);
        }

        return withdrawn;
    }
}
