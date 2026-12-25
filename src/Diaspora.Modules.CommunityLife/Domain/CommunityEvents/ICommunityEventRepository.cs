using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.CommunityLife.Domain.CommunityEvents;

/// <summary>How the module reads and writes events.</summary>
/// <summary>
/// How the module loads and stores an event it is about to change.
/// <para>
/// Identity-based access plus the two lifecycle batches. <see cref="FindStartedAsync"/> and
/// <see cref="FindEndedAsync"/> look like queries and are not: the sweep loads each batch, moves
/// its events through their states and saves, so they return tracked aggregates and belong with
/// the writes.
/// </para>
/// </summary>
public interface ICommunityEventRepository
{
    Task<CommunityEvent?> GetAsync(
        CommunityEventId id, CancellationToken cancellationToken = default);

    /// <summary>An event by its deep-link handle. See the organization repository's note on links.</summary>
    /// <summary>
    /// An event including a soft-deleted one. The counterpart of the organization member of the
    /// same name, and for the same reason: an undelete that cannot load what it is undeleting fails
    /// silently, and so does a moderator trying to look at what was taken down.
    /// </summary>
    Task<CommunityEvent?> GetIncludingDeletedAsync(
        CommunityEventId id, CancellationToken cancellationToken = default);

    Task<CommunityEvent?> GetBySlugAsync(
        string slug, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommunityEvent>> FindManyAsync(
        IReadOnlyCollection<CommunityEventId> ids, CancellationToken cancellationToken = default);

    /// <summary>Published events whose start time has passed. The lifecycle sweep's work list.</summary>
    Task<IReadOnlyList<CommunityEvent>> FindStartedAsync(
        DateTimeOffset asOf, int batchSize, CancellationToken cancellationToken = default);

    /// <summary>Running events whose end time has passed. The completion sweep's work list.</summary>
    Task<IReadOnlyList<CommunityEvent>> FindEndedAsync(
        DateTimeOffset asOf, int batchSize, CancellationToken cancellationToken = default);

    Task AddAsync(CommunityEvent communityEvent, CancellationToken cancellationToken = default);

    void Update(CommunityEvent communityEvent);
}
/// <summary>
/// Discovery: a page of events, a time window, a map viewport.
/// <para>
/// Changes when a discovery screen changes rather than when the aggregate does.
/// <see cref="FindManyAsync"/> is declared here as well as on the repository, because hydrating
/// the ids a search returned is the same operation as loading a batch by id.
/// </para>
/// </summary>
public interface ICommunityEventSearch
{
    Task<CursorPagedResult<CommunityEvent>> SearchAsync(
        EventQueryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>
    /// Events in a window, for a calendar. Bounded rather than paged, because a calendar renders a
    /// month and a caller that wants more is asking a search question.
    /// </summary>
    Task<IReadOnlyList<CommunityEvent>> FindInWindowAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        string? countryCode,
        Guid? neighborhoodAreaId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>Events with a coordinate inside a bounding box. What the nearby seam narrows with.</summary>
    Task<IReadOnlyList<CommunityEvent>> FindWithinBoxAsync(
        double minLatitude,
        double maxLatitude,
        double minLongitude,
        double maxLongitude,
        DateTimeOffset asOf,
        int limit,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommunityEvent>> FindManyAsync(
        IReadOnlyCollection<CommunityEventId> ids, CancellationToken cancellationToken = default);
}
/// <summary>
/// The questions an event command asks before it writes: is this slug free, is this a duplicate,
/// is the organizer within their live-event allowance.
/// <para>
/// Domain invariants rather than reports. They change when the organizing rules change, which is
/// not a reason for the aggregate's persistence contract to change.
/// </para>
/// </summary>
public interface ICommunityEventGuards
{
    /// <summary>Whether the organizer already has an event with that title starting that day.</summary>
    Task<bool> HasDuplicateAsync(
        UserId organizerUserId,
        string? title,
        DateTimeOffset startsAt,
        CommunityEventId? excluding,
        CancellationToken cancellationToken = default);

    /// <summary>How many live events the organizer holds. The abuse bound.</summary>
    Task<int> CountLiveByOrganizerAsync(
        UserId organizerUserId, CancellationToken cancellationToken = default);

    Task<bool> SlugExistsAsync(string slug, CancellationToken cancellationToken = default);
}
/// <summary>
/// A recurring event's occurrences.
/// <para>
/// B12.1 made an occurrence an event in its own right (ADR-021), and this is the part of the
/// repository that reasons about the series rather than about one event: which occurrences exist,
/// which need rewriting after a series edit, and which is next. Separate because it changes with
/// the recurrence model, which nothing else in the module depends on.
/// </para>
/// </summary>
public interface ICommunityEventSeries
{
    // ── Occurrences ─────────────────────────────────────────────────────────────────────────
    //
    // B12.1. An occurrence is an event, so every read above serves one; what these add is the
    // series axis, which no other caller has any use for.

    /// <summary>
    /// One series' dates, soonest first, windowed and paged.
    /// <para>
    /// <b>Tie-broken on the sequence number rather than on the slug</b>, and that is the one place
    /// the occurrence page departs from every other page in the module. The number is unique within a
    /// series and is an integer. It is a tie-break and not the order: a date that a changed pattern
    /// added has a higher number than the later dates that were there before it.
    /// </para>
    /// </summary>
    Task<CursorPagedResult<CommunityEvent>> FindOccurrencesAsync(
        EventSeriesId seriesId,
        DateTimeOffset? from,
        DateTimeOffset? to,
        bool includeNonPublic,
        string? cursor,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The occurrences a series edit has to rewrite, soonest first: still ahead of the clock, not called
    /// off, and not individually edited.
    /// <para>
    /// The conditions are the scope rules made executable. An occurrence that has happened cannot be
    /// moved, and one the organizer edited on its own is not the rule's to rewrite.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<CommunityEvent>> FindOccurrencesToRewriteAsync(
        EventSeriesId seriesId,
        DateTimeOffset notBefore,
        bool includeExceptions,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>The next date a series has that has not started. What a series card renders.</summary>
    Task<CommunityEvent?> FindNextOccurrenceAsync(
        EventSeriesId seriesId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The next date for each of several series, in two reads whatever the page size.
    /// <para>
    /// <b>The batched form exists because the single one is an N+1 the moment a page renders.</b>
    /// Twenty series asking for their own next date one at a time is twenty round trips to draw
    /// twenty cards — the same defect the event read context avoids for hosts and viewer responses,
    /// and it deserves the same answer.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<EventSeriesId, CommunityEvent>> FindNextOccurrencesAsync(
        IReadOnlyCollection<EventSeriesId> seriesIds,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Every occurrence a series has written, reduced to its day and whether it is on.
    /// <para>
    /// What makes expansion idempotent: two sweeps racing, or one retried after a partial failure,
    /// must not write the same day twice. A few columns rather than the events, because the sweep asks
    /// this before deciding whether to load anything.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<WrittenOccurrence>> FindWrittenOccurrencesAsync(
        EventSeriesId seriesId, CancellationToken cancellationToken = default);

    Task<int> CountOccurrencesAsync(
        EventSeriesId seriesId, CancellationToken cancellationToken = default);
}
/// <summary>
/// How many events are in a place, and how many organizers are new.
/// <para>
/// What B4's resource counters ask when they compose an area's page, and what the programme
/// reporting asks about first-time organizers. <see cref="SearchAsync"/> is declared here as well,
/// because a counter reaches a place's events through the same filtered search a discovery screen
/// uses.
/// </para>
/// </summary>
public interface ICommunityEventStatistics
{
    /// <summary>How many discoverable upcoming events sit in an area. B4's counter seam.</summary>
    Task<int> CountInAreaAsync(
        string areaPathPrefix, DateTimeOffset asOf, CancellationToken cancellationToken = default);

    Task<int> CountInCountryAsync(
        string countryCode, DateTimeOffset asOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Events these organisers first published in <c>[from, until)</c>, and how many of them
    /// organised one — 21 Oct 2026, for a community's statistics. A cancelled event was still
    /// published, so it counts; a deleted one does not.
    /// </summary>
    Task<(int EventCount, int OrganizerCount)> CountFirstPublishedByOrganizersAsync(
        IReadOnlyCollection<Guid> organizerUserIds,
        DateTimeOffset from,
        DateTimeOffset until,
        CancellationToken cancellationToken = default);

    Task<CursorPagedResult<CommunityEvent>> SearchAsync(
        EventQueryFilter filter, CancellationToken cancellationToken = default);
}
