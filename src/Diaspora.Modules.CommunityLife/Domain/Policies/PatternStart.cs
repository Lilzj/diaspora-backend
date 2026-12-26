using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;

namespace Diaspora.Modules.CommunityLife.Domain.Policies;

/// <summary>
/// Where the new pattern of a series starts to count (24 Dec 2026).
/// <para>
/// <b>From now, or from the date the organiser named, and never from the first date the series had.</b>
/// Counted from that one, "every two weeks" can fall on the weeks between the dates people are coming to,
/// and "ten times" can be over already.
/// </para>
/// </summary>
public static class PatternStart
{
    /// <summary>The first date of the new pattern. Null when it has none left.</summary>
    /// <param name="series">The series with the pattern it still has.</param>
    /// <param name="pattern">The pattern it is to have.</param>
    /// <param name="time">The time of day and the zone it is to have.</param>
    /// <param name="named">The day the change was asked from. Null for the entire series.</param>
    /// <param name="written">Every occurrence of the series.</param>
    /// <param name="now">When the change is made.</param>
    public static DateOnly? For(
        EventSeries series,
        RecurrenceRule pattern,
        SeriesSchedule time,
        DateOnly? named,
        IReadOnlyCollection<WrittenOccurrence> written,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(pattern);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(written);

        var today = time.ToLocalDate(now);
        var soonest = time.ToStart(today) > now ? today : today.AddDays(1);

        // The next date people are coming to. It can be today's at a time the new one has passed, or one
        // from before the first date of the pattern the series has: "this and future" leaves those.
        var next = written
            .Where(occurrence => occurrence.IsToCome(now))
            .Select(occurrence => (DateOnly?)occurrence.Day)
            .Min();

        // Not before the named date, or without one before the first the series has. And not before now.
        var from = Later(
            named ?? Earlier(series.Schedule.FirstLocalDate, next), Earlier(soonest, next));

        // In step with the date that was named, or with the next one. A series that has none left is in
        // step with the one that would have come next.
        var reference = named >= from
            ? from
            : next
                ?? RecurrenceExpander.NextDate(series.Recurrence, series.Schedule.FirstLocalDate, from)
                ?? from;

        // The days nothing more comes of: held already, today included, or called off by hand.
        var over = written
            .Where(occurrence => !occurrence.IsToCome(now) && !occurrence.LeftThePattern)
            .Select(occurrence => occurrence.Day)
            .Concat(series.Exceptions
                .Where(exception => exception.Reason != SeriesExceptionReason.Moved)
                .Select(exception => exception.LocalDate))
            .ToHashSet();

        return RecurrenceExpander.FirstInStep(pattern, reference, from, over);
    }

    private static DateOnly Earlier(DateOnly day, DateOnly? other) =>
        other is { } earlier && earlier < day ? earlier : day;

    private static DateOnly Later(DateOnly day, DateOnly other) => other > day ? other : day;
}
