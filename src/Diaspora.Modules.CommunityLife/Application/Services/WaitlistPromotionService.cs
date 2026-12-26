using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Gives an event's free places to the people waiting for one. For a member who withdraws or is erased, and
/// for an organiser who raises the limit or takes it away (25 Dec 2026).
/// <para>
/// <b>In whatever save the caller makes.</b> A place that is free for the length of a separate request is a
/// place two people can be told they have, and the second of them finds out at the door.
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
/// the sweep settles attendance hours after the end. An erasure reaches every response a member ever made,
/// and telling somebody they are off the waiting list for last week's dinner would be the platform's
/// mistake, not good news.
/// </para>
/// </summary>
public sealed class WaitlistPromotionService
{
    private readonly IEventRsvpRepository _rsvps;
    private readonly IOptions<CommunityLifeOptions> _options;
    private readonly IGuidGenerator _guids;

    public WaitlistPromotionService(
        IEventRsvpRepository rsvps, IOptions<CommunityLifeOptions> options, IGuidGenerator guids)
    {
        _rsvps = rsvps;
        _options = options;
        _guids = guids;
    }

    /// <summary>Fills the free places from the waiting list. Stages only; the caller saves.</summary>
    /// <param name="released">
    /// Places given up in this same save. The event's counters settle when it is saved, so until then they
    /// still count these as taken.
    /// </param>
    public async Task PromoteAsync(
        CommunityEvent communityEvent,
        DateTimeOffset now,
        int released = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        if (!_options.Value.EnableWaitlist
            || !EventStatusTransitions.AcceptsRsvp(communityEvent.Status)
            || communityEvent.Schedule.HasEnded(now))
        {
            return;
        }

        var free = communityEvent.Capacity.Maximum is { } maximum
            ? maximum - communityEvent.Capacity.GoingCount + released
            : int.MaxValue;

        // Read past the ones already seen rather than from the front again: nothing is saved in between, so
        // the ones promoted here are still waiting as far as the database knows.
        for (var seen = 0; free > 0; seen += CommunityLifeLimits.MaxPageSize)
        {
            var waiting = await _rsvps.FindWaitlistAsync(
                communityEvent.Id, seen, CommunityLifeLimits.MaxPageSize, cancellationToken);

            foreach (var candidate in waiting)
            {
                // Whole parties only. See the class summary.
                if (candidate.PartySize <= free
                    && candidate.Promote(_guids.NewSequentialGuid(), now).IsSuccess)
                {
                    _rsvps.Update(candidate);
                    free -= candidate.PartySize;
                }
            }

            if (waiting.Count < CommunityLifeLimits.MaxPageSize)
            {
                return;
            }
        }
    }
}
