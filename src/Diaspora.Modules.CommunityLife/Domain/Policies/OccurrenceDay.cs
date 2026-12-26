using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;

namespace Diaspora.Modules.CommunityLife.Domain.Policies;

/// <summary>
/// Which day of its series an occurrence is (24 Dec 2026). Occurrences and patterns are matched by it.
/// <para>
/// <b>The day the series gave it, wherever it was moved since</b>, because that is the day a pattern has
/// or does not have. Read in the occurrence's own time zone and not in the series': a series that was put
/// into another zone later did not change which evening its earlier dates were on.
/// </para>
/// </summary>
public static class OccurrenceDay
{
    public static DateOnly Of(CommunityEvent occurrence)
    {
        ArgumentNullException.ThrowIfNull(occurrence);

        return Of(
            occurrence.OriginalStartsAt ?? occurrence.Schedule.StartsAt, occurrence.Schedule.TimeZoneId);
    }

    /// <summary>The local day of an instant, so that a query's row can be asked without the aggregate.</summary>
    public static DateOnly Of(DateTimeOffset startsAt, string timeZoneId) =>
        SeriesSchedule.LocalDateOf(startsAt, timeZoneId);
}
