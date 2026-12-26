using Diaspora.Modules.CommunityLife.Domain.Analytics;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.CommunityLife.Observability;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Writes a series' dates as real events.
/// <para>
/// <b>The single place an occurrence is ever created.</b> Creation from the series endpoint, top-up
/// from the sweep, and regeneration after a rule change all come through here, so there is exactly
/// one answer to what an occurrence is stamped with and exactly one place the horizon moves.
/// </para>
/// <para>
/// <b>Idempotent on the day, and that is what makes it safe to retry.</b> Two sweeps racing, a rebase
/// that took the mark back, a pass that failed after writing half a batch — all three end up asking to
/// write a day that already has an occurrence, and all three skip it. The check reads deleted rows too,
/// because a date the organizer deleted must not come back.
/// </para>
/// <para>
/// <b>It used to ask by number, and that was wrong as soon as a pattern changed (24 Dec 2026):</b> the
/// tenth date of the new pattern counted as written because the old one had a tenth, on another day.
/// A number is now only given, to each new date the next one, and never matched.
/// </para>
/// <para>
/// <b>It does not save.</b> The caller owns the unit of work — a create commits the series and its
/// first dates together, and the sweep commits a batch — so this never decides when a transaction
/// ends.
/// </para>
/// </summary>
public sealed class EventSeriesExpansionService
{
    private readonly ICommunityEventRepository _events;
    private readonly ICommunityEventSeries _series;
    private readonly IEventAnalyticsRepository _analytics;
    private readonly CommunityLifeSlugAllocator _slugs;
    private readonly IOptions<CommunityLifeOptions> _options;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public EventSeriesExpansionService(
        ICommunityEventRepository events,
        ICommunityEventSeries series,
        IEventAnalyticsRepository analytics,
        CommunityLifeSlugAllocator slugs,
        IOptions<CommunityLifeOptions> options,
        IGuidGenerator guids,
        IClock clock)
    {
        _events = events;
        _series = series;
        _analytics = analytics;
        _slugs = slugs;
        _options = options;
        _guids = guids;
        _clock = clock;
    }

    /// <summary>
    /// Writes whatever the series is missing up to the horizon, and records how far it got.
    /// </summary>
    /// <returns>The occurrences written, soonest first. Empty when there was nothing to do.</returns>
    public Task<IReadOnlyList<CommunityEvent>> ExpandAsync(
        EventSeries series, CancellationToken cancellationToken = default) =>
        WriteMissingAsync(series, before: null, cancellationToken);

    /// <summary>
    /// Writes every day that is missing before one, for "this and future" to change the series from there
    /// on. The series keeps one pattern and one set of words, so a day before the named one that is written
    /// later would get the new ones, or would not be written at all.
    /// </summary>
    public Task<IReadOnlyList<CommunityEvent>> ExpandBeforeAsync(
        EventSeries series, DateOnly day, CancellationToken cancellationToken = default) =>
        WriteMissingAsync(series, day, cancellationToken);

    private async Task<IReadOnlyList<CommunityEvent>> WriteMissingAsync(
        EventSeries series, DateOnly? before, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(series);

        if (!series.GeneratesOccurrences)
        {
            return [];
        }

        var now = _clock.UtcNow;
        var options = _options.Value;

        var horizon = DateOnly.FromDateTime(
            now.UtcDateTime.AddDays(Math.Clamp(options.SeriesHorizonDays, 1, 3_650)));

        var batch = Math.Clamp(
            options.MaxOccurrencesPerExpansion, 1, CommunityLifeLimits.MaxSeriesOccurrences);

        if (before is { } day)
        {
            horizon = day <= horizon ? day.AddDays(-1) : horizon;
            batch = CommunityLifeLimits.MaxSeriesOccurrences;
        }

        var written = await _series.FindWrittenOccurrencesAsync(series.Id, cancellationToken);
        var remaining = Math.Min(batch, CommunityLifeLimits.MaxSeriesOccurrences - written.Count);

        if (remaining <= 0)
        {
            return [];
        }

        var taken = written.SelectMany(occurrence => occurrence.TakenDays).ToHashSet();
        var removed = series.ExceptionDates;

        // Every day up to the horizon and not only a batch of them, so a run whose first days are all passed
        // over still finds the unwritten ones behind them — which is exactly the shape a changed pattern
        // produces.
        var slots = RecurrenceExpander.Expand(
            series.Recurrence,
            series.Schedule,
            after: series.MaterialisedThrough,
            maxSlots: int.MaxValue,
            notAfterLocalDate: horizon);

        var created = new List<CommunityEvent>();
        var sequence = series.LastMaterialisedSequence;
        DateOnly? through = null;

        // The handles this run has issued. The repository can only see committed rows, so without
        // this every occurrence in one batch is offered the same free slug and the insert fails on
        // the unique index. Seeded with the bare title so every occurrence carries its own date —
        // "sunday-service-2026-08-09" is a link somebody can read, and one date silently holding
        // the undated handle would be the odd one out.
        var reserved = new HashSet<string>(StringComparer.Ordinal)
        {
            CommunityLifeSlug.FromText(series.Title.Value).Value
        };

        foreach (var slot in slots)
        {
            if (!taken.Contains(slot.LocalDate))
            {
                // Before the mark moves: the next pass resumes behind it, and a day it had passed
                // without writing would never get its occurrence.
                if (created.Count >= remaining)
                {
                    break;
                }

                // A day that is not written uses its number up, as an excluded one always has.
                sequence++;

                // Not one the organizer removed, and not one that is over: a series that was paused, or
                // begins in the past, goes on from today.
                if (!removed.Contains(slot.LocalDate)
                    && slot.EndsAt > now
                    && await WriteAsync(series, slot, sequence, reserved, now, cancellationToken)
                        is { } occurrence)
                {
                    created.Add(occurrence);
                }
            }

            through = slot.LocalDate;
        }

        // The mark moves even when nothing was written. A series whose whole horizon is exceptions
        // would otherwise be re-examined by every sweep pass forever.
        if (through is { } reached)
        {
            series.RecordMaterialisation(sequence, reached, created.Count, now);
        }
        else if (before is null && IsOver(series, written, now))
        {
            // Nothing more will ever be generated, so the series is finished rather than quiet, and
            // saying so is what stops the sweep reconsidering it on every pass for the rest of the
            // deployment's life. Not on the way to a change, which may be what makes it go on.
            series.Complete(now);
        }

        if (created.Count > 0)
        {
            CommunityLifeTelemetry.OccurrencesMaterialised.Add(created.Count);
        }

        return created;
    }

    /// <summary>
    /// Whether none of its occurrences is still to come and the rule has no further date either.
    /// <para>
    /// <b>The distinction between "finished" and "as far ahead as we write" — and getting it wrong
    /// completed every weekly series the moment it was published.</b> An expansion up to the horizon
    /// that finds nothing means one of two entirely different things: the rule has run out, or the
    /// dates up to the horizon are already written. This asks the rule on its own, with no horizon,
    /// which terminates because the expander's walk is bounded.
    /// </para>
    /// <para>
    /// A rule that has run out is not over while people are coming to its dates (24 Dec 2026). The last
    /// can be months ahead, and a finished series can be neither changed nor called off.
    /// </para>
    /// </summary>
    private static bool IsOver(
        EventSeries series, IEnumerable<WrittenOccurrence> written, DateTimeOffset now) =>
        !written.Any(occurrence => occurrence.IsOn && occurrence.StartsAt >= now)
        && RecurrenceExpander.Expand(
            series.Recurrence,
            series.Schedule,
            series.ExceptionDates,
            after: series.MaterialisedThrough,
            maxSlots: 1).Count == 0;

    /// <summary>
    /// Stamps one date out of the series template.
    /// <para>
    /// <b>Every failure here is skipped rather than propagated</b>, and the reason is the batch: one
    /// date whose slug allocation collides twelve times, or whose schedule is refused because the
    /// horizon reached a moment already past, must not abandon the twenty-five dates behind it. The
    /// mark moves over a skipped date like over any other, so no later pass tries it again.
    /// </para>
    /// </summary>
    private async Task<CommunityEvent?> WriteAsync(
        EventSeries series,
        RecurrenceSlot slot,
        int sequence,
        HashSet<string> reserved,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var schedule = EventSchedule.Create(
            slot.StartsAt,
            slot.EndsAt,
            series.Schedule.TimeZoneId,
            registrationDeadline: null,
            checkInOpensAt: null);

        if (schedule.IsFailure)
        {
            return null;
        }

        var slug = await _slugs.ForEventAsync(
            series.Title.Value, slot.StartsAt, reserved, cancellationToken);

        reserved.Add(slug.Value);

        // Fresh value objects, never the series' own instances. Handing an owned type to a second
        // aggregate re-parents it rather than copying it, and the first aggregate's columns are
        // written as nulls. See EventSeriesTemplate.
        var drafted = CommunityEvent.Draft(
            CommunityEventId.From(_guids.NewSequentialGuid()),
            series.OrganizationId,
            series.OrganizerUserId,
            EventSeriesTemplate.Title(series),
            slug,
            EventSeriesTemplate.Description(series),
            series.CategoryKey,
            schedule.Value,
            EventSeriesTemplate.Location(series),
            EventSeriesTemplate.Venue(series),
            series.AttendanceMode,
            now);

        if (drafted.IsFailure)
        {
            return null;
        }

        var occurrence = drafted.Value;

        var attached = occurrence.AttachToSeries(series.Id, sequence);

        if (attached.IsFailure)
        {
            return null;
        }

        var content = occurrence.UpdateContent(
            baseRevision: null,
            series.OrganizerUserId,
            audience: EventSeriesTemplate.Audience(series),
            contact: EventSeriesTemplate.Contact(series),
            hostName: series.HostName,
            requiresRsvp: series.RequiresRsvp,
            isAttendeeListPublic: series.IsAttendeeListPublic);

        if (content.IsFailure)
        {
            return null;
        }

        if (series.CapacityMaximum is { } maximum)
        {
            occurrence.SetCapacity(maximum, baseRevision: null);
        }

        occurrence.SetVisibility(series.Visibility, baseRevision: null);

        // A published series announces its dates as they are written.
        if (series.PublishesOccurrences)
        {
            occurrence.Publish(now, series.OrganizerUserId);
        }

        await _events.AddAsync(occurrence, cancellationToken);

        await _analytics.AddAsync(
            EventAnalytics.Open(
                EventAnalyticsId.From(_guids.NewSequentialGuid()),
                occurrence.Id,
                series.OrganizationId,
                series.Location.CountryCode,
                series.CategoryKey,
                series.Location.NeighborhoodAreaId,
                now),
            cancellationToken);

        return occurrence;
    }
}
