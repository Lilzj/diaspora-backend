using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Calling an event off, for everybody who does: the organiser of one event, the organiser of a series,
/// and the erasure of an organiser's account (22 Dec 2026).
/// <para>
/// <b>Every response is released with its own decline reason, and that reason is the point.</b> Somebody
/// whose event was cancelled did nothing wrong; a reputation signal that could not tell their released
/// place from a no-show would punish them for the organizer's decision. The counters settle through the
/// ordinary status handler, so the event's figures fall to zero by the path every other release uses.
/// </para>
/// <para>
/// <b>The cancellation is saved before the responses are released, and each page of them before the next is
/// read.</b> A handler does both inside its request's transaction, with <see cref="ReleaseAllAsync"/>. An
/// erasure saves phase by phase, so it asks for one page at a time and decides when to save.
/// </para>
/// </summary>
public sealed class EventCancellationService
{
    private const int BatchSize = 200;

    private readonly ICommunityEventRepository _events;
    private readonly IEventRsvpRepository _rsvps;
    private readonly IGuidGenerator _guids;

    public EventCancellationService(
        ICommunityEventRepository events, IEventRsvpRepository rsvps, IGuidGenerator guids)
    {
        _events = events;
        _rsvps = rsvps;
        _guids = guids;
    }

    /// <summary>
    /// Calls one event off.
    /// <para>
    /// Before its responses are released, so the domain event carries the number of people it affected
    /// rather than a count the release has already driven to zero.
    /// </para>
    /// </summary>
    /// <param name="series">
    /// The series being called off with it, which counts the date as cancelled. Null for an event
    /// cancelled on its own.
    /// </param>
    public Result Cancel(
        CommunityEvent communityEvent,
        UserId? cancelledBy,
        string? reason,
        DateTimeOffset now,
        EventSeries? series = null)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        var cancelled = communityEvent.Cancel(now, cancelledBy, reason);

        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        _events.Update(communityEvent);
        series?.RecordOccurrenceCancelled(now);

        return cancelled;
    }

    /// <summary>
    /// Gives back every place at an event whose cancellation is saved, a page at a time, each saved before the
    /// next is read.
    /// </summary>
    public async Task ReleaseAllAsync(
        CommunityEventId eventId,
        IUnitOfWork unitOfWork,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(unitOfWork);

        while (await ReleaseNextAsync(eventId, now, cancellationToken) > 0)
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Releases the next page of responses to a cancelled event, and says how many. Nought when nobody is
    /// left to release.
    /// <para>
    /// The caller saves before asking again: the page is read by status, so an unsaved one would come
    /// back.
    /// </para>
    /// </summary>
    public async Task<int> ReleaseNextAsync(
        CommunityEventId eventId, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var batch = await _rsvps.FindReleasableAsync(eventId, BatchSize, cancellationToken);
        var released = 0;

        foreach (var rsvp in batch)
        {
            if (rsvp.ReleaseForCancelledEvent(_guids.NewSequentialGuid(), now).IsSuccess)
            {
                _rsvps.Update(rsvp);
                released++;
            }
        }

        return released;
    }
}
