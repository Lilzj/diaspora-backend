using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Series;

/// <summary>
/// Edits a repeating event at one of three scopes.
/// <para>
/// <b>The scope is the whole design, and it is the caller's to choose.</b> "Move the Tuesday meetup
/// to seven o'clock" means this week, or from now on, or the whole pattern — three acts with three
/// different sets of people to tell. This handler does exactly what the scope says and nothing more:
/// </para>
/// <list type="bullet">
/// <item>
/// <b>ThisOccurrence</b> touches one event and marks it an exception, so later series-wide edits
/// step over it. The rule is untouched, and a request that tried to change the rule at this scope is
/// refused rather than quietly widened.
/// </item>
/// <item>
/// <b>ThisAndFuture</b> rewrites the template and every occurrence from the named one on that has not
/// already happened. A new rule counts from the named date.
/// </item>
/// <item>
/// <b>EntireSeries</b> rewrites the template and every occurrence still ahead of the clock. A new rule
/// counts from now. Dates already held are never touched — an event that happened cannot be moved, and
/// rewriting its attendance would erase who came.
/// </item>
/// </list>
/// <para>
/// <b>Nobody is ever moved from one day to another (24 Dec 2026).</b> An occurrence and a new rule are
/// matched by the day. A day both have keeps its occurrence and the people going to it; one the rule no
/// longer has is called off and they are told; one it adds is a new date. A new time of day moves each
/// date within its own day. They used to be matched by number, with the rule counted from the series'
/// first date, and somebody going on 29 December found themselves going on 2 March.
/// </para>
/// <para>
/// <b>Individually edited occurrences are skipped at the two wide scopes</b>, whether they were edited
/// here or as events of their own. The organizer who moved one week to a different hall meant it, and a
/// series-wide edit that quietly moved it back would undo a deliberate act without saying so.
/// </para>
/// </summary>
public sealed class UpdateEventSeriesCommandHandler
    : ICommandHandler<UpdateEventSeriesCommand, EventSeriesResponse>
{
    private readonly IEventSeriesRepository _series;
    private readonly ICommunityEventRepository _events;
    private readonly ICommunityEventSeries _communityEventSeries;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly CommunityLifeNeighborhoodResolver _neighborhoods;
    private readonly EventSeriesExpansionService _expansion;
    private readonly EventCancellationService _cancellations;
    private readonly EventSeriesReadContext _read;
    private readonly IClock _clock;

    public UpdateEventSeriesCommandHandler(
        IEventSeriesRepository series,
        ICommunityEventRepository events,
        ICommunityEventSeries communityEventSeries,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        CommunityLifeNeighborhoodResolver neighborhoods,
        EventSeriesExpansionService expansion,
        EventCancellationService cancellations,
        EventSeriesReadContext read,
        IClock clock)
    {
        _series = series;
        _events = events;
        _communityEventSeries = communityEventSeries;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _neighborhoods = neighborhoods;
        _expansion = expansion;
        _cancellations = cancellations;
        _read = read;
        _clock = clock;
    }

    public async Task<Result<EventSeriesResponse>> Handle(
        UpdateEventSeriesCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var series = await _series.GetAsync(
            EventSeriesId.From(command.SeriesId), cancellationToken);

        if (series is null)
        {
            return Result.Failure<EventSeriesResponse>(CommunityLifeErrors.EventSeriesNotFound);
        }

        var caller = await _authorization.RequireSeriesWriteAsync(series, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<EventSeriesResponse>(caller.Error);
        }

        var request = command.Request;

        if (CommunityLifeSharedMapper.ParseEnum<SeriesEditScope>(request.Scope)
            is not { } scope)
        {
            return Result.Failure<EventSeriesResponse>(CommunityLifeErrors.SeriesScopeInvalid);
        }

        if (request is { ClearCapacity: true, Capacity: not null })
        {
            return Result.Failure<EventSeriesResponse>(CommunityLifeErrors.CapacityConflict);
        }

        var anchor = await ResolveAnchorAsync(series, scope, request, cancellationToken);

        if (anchor.IsFailure)
        {
            return Result.Failure<EventSeriesResponse>(anchor.Error);
        }

        var applied = scope == SeriesEditScope.ThisOccurrence
            ? await ApplyToOneAsync(series, anchor.Value!, request, caller.Value, cancellationToken)
            : await ApplyToSeriesAsync(series, scope, anchor.Value, request, caller.Value, cancellationToken);

        if (applied.IsFailure)
        {
            return Result.Failure<EventSeriesResponse>(applied.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        await ReleasePlacesAsync(applied.Value, cancellationToken);

        return Result.Success(await _read.ToResponseAsync(series, cancellationToken));
    }

    /// <summary>
    /// Gives back the places on the dates that were called off, as calling off one event does. After the
    /// save, and a page at a time with each saved before the next is read.
    /// </summary>
    private async Task ReleasePlacesAsync(
        IReadOnlyList<CommunityEventId> calledOff, CancellationToken cancellationToken)
    {
        foreach (var occurrenceId in calledOff)
        {
            while (await _cancellations.ReleaseNextAsync(
                occurrenceId, _clock.UtcNow, cancellationToken) > 0)
            {
                await _unitOfWork.SaveChangesAsync(cancellationToken);
            }
        }
    }

    /// <summary>
    /// The occurrence the scope is measured from.
    /// <para>
    /// Required for the two narrow scopes and refused for neither of them silently: guessing would
    /// move a hundred dates or none, which is exactly what the scope exists to prevent.
    /// </para>
    /// </summary>
    private async Task<Result<CommunityEvent?>> ResolveAnchorAsync(
        EventSeries series,
        SeriesEditScope scope,
        UpdateEventSeriesRequest request,
        CancellationToken cancellationToken)
    {
        if (scope == SeriesEditScope.EntireSeries)
        {
            return Result.Success<CommunityEvent?>(null);
        }

        if (request.OccurrenceId is not { } occurrenceId || occurrenceId == Guid.Empty)
        {
            return Result.Failure<CommunityEvent?>(CommunityLifeErrors.SeriesScopeInvalid);
        }

        var occurrence = await _events.GetAsync(
            CommunityEventId.From(occurrenceId), cancellationToken);

        if (occurrence is null || occurrence.SeriesId != series.Id)
        {
            return Result.Failure<CommunityEvent?>(CommunityLifeErrors.OccurrenceNotFound);
        }

        return Result.Success<CommunityEvent?>(occurrence);
    }

    /// <summary>
    /// One date, edited on its own.
    /// <para>
    /// Delegates to the ordinary event methods — the same content update, the same relocation, the
    /// same occurrence reschedule any single date gets — because an occurrence is an event and
    /// editing one through a second code path would be two implementations of one act.
    /// </para>
    /// </summary>
    /// <returns>The dates it called off, which one date edited on its own never is.</returns>
    private async Task<Result<IReadOnlyList<CommunityEventId>>> ApplyToOneAsync(
        EventSeries series,
        CommunityEvent occurrence,
        UpdateEventSeriesRequest request,
        UserId caller,
        CancellationToken cancellationToken)
    {
        if (request.Recurrence is not null)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(
                CommunityLifeErrors.SeriesScopeInvalid);
        }

        var changed = new List<string>();

        var content = BuildContent(request);

        if (content.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(content.Error);
        }

        var updated = occurrence.UpdateContent(
            request.BaseRevision,
            caller,
            content.Value.Title,
            content.Value.Description,
            audience: null,
            content.Value.Contact,
            request.HostName,
            request.RequiresRsvp,
            request.IsAttendeeListPublic);

        if (updated.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(updated.Error);
        }

        changed.AddRange(updated.Value);

        if (NamesCapacity(request))
        {
            var set = occurrence.SetCapacity(request.Capacity, baseRevision: null);

            if (set.IsFailure)
            {
                return Result.Failure<IReadOnlyList<CommunityEventId>>(set.Error);
            }

            changed.Add(nameof(CommunityEvent.Capacity));
        }

        var relocated = await RelocateAsync(occurrence, request, caller, cancellationToken);

        if (relocated.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(relocated.Error);
        }

        changed.AddRange(relocated.Value);

        var moved = MoveOccurrence(series, occurrence, request, caller);

        if (moved.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(moved.Error);
        }

        changed.AddRange(moved.Value);

        if (changed.Count == 0)
        {
            return Result.Success<IReadOnlyList<CommunityEventId>>([]);
        }

        // Marked whatever changed, not only a move: an occurrence whose title or hall the organizer
        // set by hand is one a series-wide edit must leave alone.
        occurrence.MarkSeriesException();
        _events.Update(occurrence);

        series.RaiseUpdated(
            SeriesEditScope.ThisOccurrence,
            changed,
            caller,
            isMaterialChange: moved.Value.Count > 0 || relocated.Value.Count > 0,
            affectedOccurrenceCount: 1);

        _series.Update(series);

        return Result.Success<IReadOnlyList<CommunityEventId>>([]);
    }

    /// <summary>
    /// The template and every occurrence within scope.
    /// <para>
    /// The rule is rebased first, then the occurrences are rewritten from it, then the expansion
    /// service fills whatever the new rule reaches that the old one did not. The order matters: an
    /// expansion run before the rebase would write dates from the rule being replaced.
    /// </para>
    /// </summary>
    /// <returns>The dates it called off.</returns>
    private async Task<Result<IReadOnlyList<CommunityEventId>>> ApplyToSeriesAsync(
        EventSeries series,
        SeriesEditScope scope,
        CommunityEvent? anchor,
        UpdateEventSeriesRequest request,
        UserId caller,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var changed = new List<string>();

        // Null for the entire series, which has no first day to leave the earlier ones alone before.
        DateOnly? from = anchor is null ? null : OccurrenceDay.Of(anchor);

        // The days before a named one keep what the series says now, also those the job has yet to write.
        if (from is { } named)
        {
            await _expansion.ExpandBeforeAsync(series, named, cancellationToken);
        }

        var content = BuildContent(request);

        if (content.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(content.Error);
        }

        var updated = series.UpdateContent(
            request.BaseRevision,
            content.Value.Title,
            content.Value.Description,
            audience: null,
            content.Value.Contact,
            request.HostName,
            request.Capacity,
            request.RequiresRsvp,
            request.IsAttendeeListPublic,
            request.ClearCapacity == true);

        if (updated.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(updated.Error);
        }

        changed.AddRange(updated.Value);

        var relocated = await RelocateSeriesAsync(series, request, cancellationToken);

        if (relocated.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(relocated.Error);
        }

        changed.AddRange(relocated.Value);

        var rebased = await RebaseAsync(series, request, from, now, cancellationToken);

        if (rebased.IsFailure)
        {
            return Result.Failure<IReadOnlyList<CommunityEventId>>(rebased.Error);
        }

        changed.AddRange(rebased.Value);

        if (changed.Count == 0)
        {
            return Result.Success<IReadOnlyList<CommunityEventId>>([]);
        }

        var (affected, calledOff) = await RewriteOccurrencesAsync(
            series,
            request,
            from,
            patternChanged: rebased.Value.Contains(nameof(EventSeries.Recurrence)),
            now,
            caller,
            cancellationToken);

        _series.Update(series);

        // Fills whatever the new rule reaches that the old one did not. A weekly rule widened to
        // twice weekly has twice as many dates inside the same horizon, and without this they would
        // not appear until the sweep next ran.
        await _expansion.ExpandAsync(series, cancellationToken);

        series.RaiseUpdated(
            scope,
            changed,
            caller,
            isMaterialChange: rebased.Value.Count > 0 || relocated.Value.Count > 0,
            affected);

        return Result.Success(calledOff);
    }

    /// <summary>
    /// Restates the occurrences in scope, and calls off the ones a new rule no longer has.
    /// <para>
    /// <b>Only what is still ahead, and only what the rule still owns.</b> Both conditions are in the
    /// query rather than here, so an occurrence that already happened is never loaded and an
    /// individually edited one is never considered.
    /// </para>
    /// <para>
    /// <b>Only a new rule calls anything off</b>, because only then is a day missing from it for a reason.
    /// After "this and future" the earlier dates still follow the rule from before, and a save that
    /// corrects the title must not take them away.
    /// </para>
    /// </summary>
    private async Task<(int Affected, IReadOnlyList<CommunityEventId> CalledOff)> RewriteOccurrencesAsync(
        EventSeries series,
        UpdateEventSeriesRequest request,
        DateOnly? from,
        bool patternChanged,
        DateTimeOffset now,
        UserId caller,
        CancellationToken cancellationToken)
    {
        var ahead = await _communityEventSeries.FindOccurrencesToRewriteAsync(
            series.Id,
            now,
            includeExceptions: false,
            CommunityLifeLimits.MaxSeriesOccurrences,
            cancellationToken);

        var occurrences = ahead
            .Select(occurrence => (Occurrence: occurrence, Day: OccurrenceDay.Of(occurrence)))
            .Where(date => from is null || date.Day >= from)
            .ToList();

        if (occurrences.Count == 0)
        {
            return (0, []);
        }

        var pattern = patternChanged
            ? RecurrenceExpander
                .Expand(
                    series.Recurrence,
                    series.Schedule,
                    maxSlots: int.MaxValue,
                    notAfterLocalDate: occurrences.Max(date => date.Day))
                .Select(slot => slot.LocalDate)
                .ToHashSet()
            : null;

        var affected = 0;
        var calledOff = new List<CommunityEventId>();

        foreach (var (occurrence, day) in occurrences)
        {
            if (pattern?.Contains(day) == false)
            {
                // Called off rather than left standing: a weekly meeting changed to monthly must not
                // leave three orphaned Tuesdays on the calendar that belong to nothing and that the
                // series will never mention again.
                if (_cancellations.Cancel(
                        occurrence, caller, WrittenOccurrence.PatternChanged, now, series).IsSuccess)
                {
                    calledOff.Add(occurrence.Id);
                }
            }
            else if (Restate(series, occurrence, request, caller, now))
            {
                _events.Update(occurrence);
                affected++;
            }
        }

        return (affected + calledOff.Count, calledOff);
    }

    /// <summary>
    /// One occurrence, given what the request says about every date in scope.
    /// <para>
    /// <b>Only what the request names.</b> A save that changes the rule alone leaves the dates that stay
    /// exactly as they are, and tells the people going to them nothing.
    /// </para>
    /// </summary>
    private static bool Restate(
        EventSeries series,
        CommunityEvent occurrence,
        UpdateEventSeriesRequest request,
        UserId caller,
        DateTimeOffset now)
    {
        var changed = NamesTime(request) && Retime(occurrence, request, caller, now);

        // Fresh value objects, never the series' own instances — handing an owned type to a second
        // aggregate re-parents it rather than copying it. See EventSeriesTemplate.
        var content = occurrence.UpdateContent(
            baseRevision: null,
            caller,
            request.Title is null ? null : EventSeriesTemplate.Title(series),
            NamesDescription(request) ? EventSeriesTemplate.Description(series) : null,
            audience: null,
            request.Contact is null ? null : EventSeriesTemplate.Contact(series),
            request.HostName,
            request.RequiresRsvp,
            request.IsAttendeeListPublic);

        changed |= content.IsSuccess && content.Value.Count > 0;

        if (NamesPlace(request)
            && (occurrence.Location != series.Location
                || occurrence.Venue != series.Venue
                || occurrence.AttendanceMode != series.AttendanceMode))
        {
            changed |= occurrence
                .Relocate(
                    EventSeriesTemplate.Location(series),
                    EventSeriesTemplate.Venue(series),
                    series.AttendanceMode,
                    null,
                    caller)
                .IsSuccess;
        }

        if (NamesCapacity(request) && series.CapacityMaximum != occurrence.Capacity.Maximum)
        {
            // Refused below what is already committed, and that refusal is correct even here: a
            // series shrunk to forty seats cannot un-seat the sixty people already told they had one.
            changed |= occurrence.SetCapacity(series.CapacityMaximum, null).IsSuccess;
        }

        return changed;
    }

    /// <summary>
    /// Moves an occurrence to the new time within its own day.
    /// <para>
    /// The ordinary reschedule, not the occurrence one: this date is moving because the series moved, so
    /// it is still where the series puts it and is not an exception to anything.
    /// </para>
    /// <para>
    /// Today's date keeps its time when the new one has gone already. People are on their way to it.
    /// </para>
    /// </summary>
    private static bool Retime(
        CommunityEvent occurrence, UpdateEventSeriesRequest request, UserId caller, DateTimeOffset now)
    {
        var schedule = TimeOf(occurrence, request);

        return schedule.IsSuccess
            && schedule.Value != occurrence.Schedule
            && schedule.Value.StartsAt > now
            && occurrence.Reschedule(schedule.Value, null, caller, now).IsSuccess;
    }

    /// <summary>The time of an occurrence with what the request names in it, on the day it has now.</summary>
    private static Result<EventSchedule> TimeOf(CommunityEvent occurrence, UpdateEventSeriesRequest request)
    {
        var time = WithNamed(SeriesSchedule.Of(occurrence.Schedule), request);

        if (time.IsFailure)
        {
            return Result.Failure<EventSchedule>(time.Error);
        }

        var day = time.Value.FirstLocalDate;

        return EventSchedule.Create(
            time.Value.ToStart(day),
            time.Value.ToEnd(day),
            time.Value.TimeZoneId,
            registrationDeadline: null,
            checkInOpensAt: null);
    }

    /// <summary>
    /// A time with what the request names in it.
    /// <para>
    /// <b>What it does not name stays the occurrence's own</b>, and is not taken from the series. One that was
    /// moved, or is from before a "this and future" change, can start at another time than the series, and a
    /// new length alone must not take that away.
    /// </para>
    /// </summary>
    private static Result<SeriesSchedule> WithNamed(
        SeriesSchedule present, UpdateEventSeriesRequest request) =>
        SeriesSchedule.Create(
            present.FirstLocalDate,
            request.StartTime ?? present.LocalStartTime,
            request.DurationMinutes ?? present.DurationMinutes,
            request.TimeZoneId ?? present.TimeZoneId);

    /// <summary>
    /// Restates the rule and the local time.
    /// <para>
    /// <b>A new rule starts from now, or from the named date</b>: see <see cref="PatternStart"/>. The same
    /// rule sent again, or a new time alone, leaves the series counting from where it does.
    /// </para>
    /// </summary>
    private async Task<Result<IReadOnlyList<string>>> RebaseAsync(
        EventSeries series,
        UpdateEventSeriesRequest request,
        DateOnly? from,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var time = WithNamed(series.Schedule, request);

        if (time.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(time.Error);
        }

        if (request.Recurrence is null)
        {
            return series.Rebase(recurrence: null, time.Value, baseRevision: null);
        }

        var recurrence = RecurrenceRuleFactory.Create(request.Recurrence);

        if (recurrence.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(recurrence.Error);
        }

        if (recurrence.Value == series.Recurrence)
        {
            return series.Rebase(recurrence: null, time.Value, baseRevision: null);
        }

        var written = await _communityEventSeries.FindWrittenOccurrencesAsync(
            series.Id, cancellationToken);

        return PatternStart.For(series, recurrence.Value, time.Value, from, written, now) is { } first
            ? series.Rebase(recurrence.Value, time.Value.StartingOn(first), baseRevision: null)
            : Result.Failure<IReadOnlyList<string>>(CommunityLifeErrors.RecurrenceProducesNothing);
    }

    // What a request says something about. Null means "leave it alone", so a limit on places has a
    // second field to take it away with.

    private static bool NamesTime(UpdateEventSeriesRequest request) =>
        request.StartTime is not null
        || request.DurationMinutes is not null
        || request.TimeZoneId is not null;

    private static bool NamesPlace(UpdateEventSeriesRequest request) =>
        request.CountryCode is not null
        || request.Venue is not null
        || request.AttendanceMode is not null;

    private static bool NamesDescription(UpdateEventSeriesRequest request) =>
        request.Summary is not null || request.Description is not null;

    private static bool NamesCapacity(UpdateEventSeriesRequest request) =>
        request.Capacity is not null || request.ClearCapacity == true;

    private async Task<Result<IReadOnlyList<string>>> RelocateSeriesAsync(
        EventSeries series,
        UpdateEventSeriesRequest request,
        CancellationToken cancellationToken)
    {
        if (!NamesPlace(request))
        {
            return Result.Success<IReadOnlyList<string>>([]);
        }

        var location = await ResolveLocationAsync(
            series.Location, request, cancellationToken);

        if (location.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(location.Error);
        }

        var venue = request.Venue is null
            ? Result.Success(series.Venue)
            : EventVenue.Create(
                request.Venue.Name,
                request.Venue.AddressLine1,
                request.Venue.AddressLine2,
                request.Venue.Landmark,
                request.Venue.PostalCode,
                request.Venue.Latitude,
                request.Venue.Longitude,
                request.Venue.OnlineUrl);

        if (venue.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(venue.Error);
        }

        var mode = CommunityLifeSharedMapper.ParseEnum<EventAttendanceMode>(request.AttendanceMode)
            ?? series.AttendanceMode;

        return series.Relocate(location.Value, venue.Value, mode, baseRevision: null);
    }

    private async Task<Result<IReadOnlyList<string>>> RelocateAsync(
        CommunityEvent occurrence,
        UpdateEventSeriesRequest request,
        UserId caller,
        CancellationToken cancellationToken)
    {
        if (!NamesPlace(request))
        {
            return Result.Success<IReadOnlyList<string>>([]);
        }

        var location = await ResolveLocationAsync(
            occurrence.Location, request, cancellationToken);

        if (location.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(location.Error);
        }

        var venue = request.Venue is null
            ? Result.Success(occurrence.Venue)
            : EventVenue.Create(
                request.Venue.Name,
                request.Venue.AddressLine1,
                request.Venue.AddressLine2,
                request.Venue.Landmark,
                request.Venue.PostalCode,
                request.Venue.Latitude,
                request.Venue.Longitude,
                request.Venue.OnlineUrl);

        if (venue.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(venue.Error);
        }

        var mode = CommunityLifeSharedMapper.ParseEnum<EventAttendanceMode>(request.AttendanceMode)
            ?? occurrence.AttendanceMode;

        var relocated = occurrence.Relocate(location.Value, venue.Value, mode, null, caller);

        return relocated.IsFailure
            ? Result.Failure<IReadOnlyList<string>>(relocated.Error)
            : Result.Success<IReadOnlyList<string>>([nameof(CommunityEvent.Location)]);
    }

    private async Task<Result<CommunityLifeLocationContext>> ResolveLocationAsync(
        CommunityLifeLocationContext current,
        UpdateEventSeriesRequest request,
        CancellationToken cancellationToken)
    {
        if (request.CountryCode is null)
        {
            return Result.Success(current.WithPlaceNames(
                request.RegionName ?? current.RegionName,
                request.CityName ?? current.CityName));
        }

        var context = CommunityLifeLocationContext.Create(
            request.CountryCode,
            request.RegionName ?? current.RegionName,
            request.CityName ?? current.CityName);

        return context.IsFailure
            ? context
            : await _neighborhoods.ResolveAsync(
                context.Value, request.NeighborhoodAreaId, cancellationToken);
    }

    /// <summary>Moves one date, when the request named a new one. See the class summary.</summary>
    private Result<IReadOnlyList<string>> MoveOccurrence(
        EventSeries series,
        CommunityEvent occurrence,
        UpdateEventSeriesRequest request,
        UserId caller)
    {
        if (request.StartTime is null && request.DurationMinutes is null)
        {
            return Result.Success<IReadOnlyList<string>>([]);
        }

        var now = _clock.UtcNow;
        var generatedDate = OccurrenceDay.Of(occurrence);

        var schedule = TimeOf(occurrence, request);

        if (schedule.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(schedule.Error);
        }

        var rescheduled = occurrence.RescheduleOccurrence(
            schedule.Value, request.BaseRevision, caller, now);

        if (rescheduled.IsFailure)
        {
            return Result.Failure<IReadOnlyList<string>>(rescheduled.Error);
        }

        // The generated date leaves the rule, so the next expansion does not put it back.
        var excluded = series.AddException(generatedDate, SeriesExceptionReason.Moved, now);

        return excluded.IsFailure
            ? Result.Failure<IReadOnlyList<string>>(excluded.Error)
            : Result.Success<IReadOnlyList<string>>([nameof(CommunityEvent.Schedule)]);
    }

    private static Result<TemplateContent> BuildContent(UpdateEventSeriesRequest request)
    {
        CommunityLifeTitle? title = null;

        if (request.Title is not null)
        {
            var built = CommunityLifeTitle.Create(request.Title);

            if (built.IsFailure)
            {
                return Result.Failure<TemplateContent>(built.Error);
            }

            title = built.Value;
        }

        CommunityLifeDescription? description = null;

        if (NamesDescription(request))
        {
            var built = CommunityLifeDescription.Create(request.Summary, request.Description);

            if (built.IsFailure)
            {
                return Result.Failure<TemplateContent>(built.Error);
            }

            description = built.Value;
        }

        ContactDetails? contact = null;

        if (request.Contact is not null)
        {
            var built = ContactDetails.Create(
                request.Contact.Phone,
                request.Contact.WhatsApp,
                request.Contact.Email,
                request.Contact.Website,
                request.Contact.ContactName);

            if (built.IsFailure)
            {
                return Result.Failure<TemplateContent>(built.Error);
            }

            contact = built.Value;
        }

        return Result.Success(new TemplateContent(title, description, contact));
    }

    /// <summary>
    /// The three template fields a series edit can carry. Deliberately no audience: the update
    /// request has no family-friendly, student or accessibility fields, so there is nothing to
    /// build one from — and a nullable member that was always null would invite somebody to wire it
    /// to a request field that does not exist.
    /// </summary>
    private sealed record TemplateContent(
        CommunityLifeTitle? Title,
        CommunityLifeDescription? Description,
        ContactDetails? Contact);
}
