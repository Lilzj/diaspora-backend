using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Policies;

namespace Diaspora.Modules.CommunityLife.Domain.Series;

/// <summary>
/// An occurrence that exists, as far as its series has to know it: which day it has, and whether it is on.
/// <para>
/// Read for every one, the ones called off and deleted included. It answers two questions about days: which
/// of them must not be written again, and where a changed pattern may start.
/// </para>
/// </summary>
public sealed record WrittenOccurrence(
    DateTimeOffset StartsAt,
    DateTimeOffset? OriginalStartsAt,
    string TimeZoneId,
    EventStatus Status,
    string? CancellationReason,
    bool IsDeleted)
{
    /// <summary>
    /// What an occurrence is called off with when a changed pattern no longer has its day. People are told
    /// it, and <see cref="LeftThePattern"/> reads it back from rows of any age, so it must stay as it is.
    /// </summary>
    public const string PatternChanged = "The repeating event's pattern changed.";

    /// <summary>The day its series gave it.</summary>
    public DateOnly Day => OccurrenceDay.Of(OriginalStartsAt ?? StartsAt, TimeZoneId);

    /// <summary>Whether it is neither called off nor removed. One that has been held still counts.</summary>
    public bool IsOn => !IsDeleted && Status is not (EventStatus.Cancelled or EventStatus.Archived);

    /// <summary>
    /// Whether a changed pattern called it off. Nobody decided against the day itself then, so a later
    /// pattern may have a new date on it. A day the organiser called off stays off.
    /// </summary>
    public bool LeftThePattern => Status == EventStatus.Cancelled && CancellationReason == PatternChanged;

    /// <summary>
    /// The days nothing may be written on: its own, unless it left the pattern, and the one it was moved to.
    /// </summary>
    public IEnumerable<DateOnly> TakenDays
    {
        get
        {
            if (!LeftThePattern)
            {
                yield return Day;
            }

            if (IsOn)
            {
                yield return OccurrenceDay.Of(StartsAt, TimeZoneId);
            }
        }
    }

    /// <summary>
    /// Whether people can still come to it on the day its series gave it or later. One moved here from a day
    /// that has gone is not counted: a pattern in step with that day would start in the past.
    /// </summary>
    public bool IsToCome(DateTimeOffset now) =>
        IsOn && StartsAt >= now && Day >= OccurrenceDay.Of(now, TimeZoneId);
}
