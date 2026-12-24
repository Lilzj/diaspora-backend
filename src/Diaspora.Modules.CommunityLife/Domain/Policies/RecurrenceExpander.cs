using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;

namespace Diaspora.Modules.CommunityLife.Domain.Policies;

/// <summary>
/// Turns a rule into dates.
/// <para>
/// <b>Pure, static and in the domain, which is the point.</b> Expansion is the one piece of this
/// feature that is neither a database question nor an HTTP question: given a rule, a local time and
/// a zone, the dates a series falls on are a fact, and a fact worth being able to test without a
/// host, a context or a clock. Every occurrence the module ever writes comes from here, so there is
/// exactly one place where "what does every other Tuesday mean" is answered.
/// </para>
/// <para>
/// <b>A count counts generated dates, not surviving ones.</b> An excluded date uses up one of the
/// "ten times" and is then dropped, which is RFC 5545's own reading of <c>COUNT</c> against
/// <c>EXDATE</c>.
/// </para>
/// <para>
/// <b>Days, and no numbers (24 Dec 2026).</b> A slot used to carry its ordinal, and a changed rule was
/// matched to the dates people had chosen by it: the tenth date became the new rule's tenth, weeks away
/// from the day they had said they would come. A day is what two rules have in common.
/// </para>
/// <para>
/// <b>Short months are skipped rather than clamped.</b> "The 31st of every month" produces no
/// February date, exactly as the standard says; clamping it to the 28th would put a monthly meeting
/// three days early once a year without anybody asking for it. The same applies to the 29th of
/// February on a yearly rule.
/// </para>
/// <para>
/// <b>Every loop is bounded.</b> A rule can be legal and generate nothing — the 31st, monthly,
/// every twelve months, starting in February — so the walk stops after
/// <see cref="MaxPeriodsExamined"/> barren periods rather than spinning.
/// </para>
/// </summary>
public static class RecurrenceExpander
{
    /// <summary>
    /// How many periods the walk will examine before giving up on a rule that is producing nothing.
    /// <para>
    /// Four hundred covers a daily rule across a year, a weekly rule across seven, and a monthly one
    /// across thirty-three — comfortably past any horizon this module materialises to.
    /// </para>
    /// </summary>
    public const int MaxPeriodsExamined = 400;

    /// <summary>
    /// The slots a rule produces, in order.
    /// </summary>
    /// <param name="rule">The recurrence.</param>
    /// <param name="schedule">The local time of day, duration and zone that resolve a date.</param>
    /// <param name="exceptions">
    /// Local dates the rule generates and that were removed — a cancelled occurrence, or one moved
    /// off its generated date. Excluded from the result, but they still use up a count.
    /// </param>
    /// <param name="after">
    /// The local date to resume behind, which is how far the dates have been written. Null on a first
    /// expansion.
    /// </param>
    /// <param name="maxSlots">How many to return. Bounds the caller's write.</param>
    /// <param name="notAfterLocalDate">
    /// The materialisation horizon. Null means "as far as the rule itself allows", which is only
    /// finite for a rule that ends.
    /// </param>
    public static IReadOnlyList<RecurrenceSlot> Expand(
        RecurrenceRule rule,
        SeriesSchedule schedule,
        IReadOnlySet<DateOnly>? exceptions = null,
        DateOnly? after = null,
        int maxSlots = 100,
        DateOnly? notAfterLocalDate = null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(schedule);

        if (maxSlots < 1)
        {
            return [];
        }

        var slots = new List<RecurrenceSlot>();
        var generated = 0;

        foreach (var date in Dates(rule, schedule.FirstLocalDate))
        {
            generated++;

            if (rule.TotalOccurrences is { } total && generated > total)
            {
                break;
            }

            if (rule.EndKind == RecurrenceEndKind.OnDate
                && rule.Until is { } until
                && date > until)
            {
                break;
            }

            if (notAfterLocalDate is { } horizon && date > horizon)
            {
                break;
            }

            if (date <= after || exceptions?.Contains(date) == true)
            {
                continue;
            }

            slots.Add(new RecurrenceSlot(date, schedule.ToStart(date), schedule.ToEnd(date)));

            if (slots.Count >= maxSlots)
            {
                break;
            }
        }

        return slots;
    }

    /// <summary>
    /// The next date of a rule from a day on, as if the rule did not end. Null when the walk has none.
    /// </summary>
    public static DateOnly? NextDate(RecurrenceRule rule, DateOnly firstDate, DateOnly from)
    {
        ArgumentNullException.ThrowIfNull(rule);

        return Dates(rule, firstDate)
            .Where(date => date >= from)
            .Select(date => (DateOnly?)date)
            .FirstOrDefault();
    }

    /// <summary>
    /// The first date of a rule that replaces another one, which is where it starts to count.
    /// <para>
    /// <b>In step with a date the series already has.</b> "Every two weeks" can mean this week or the
    /// next, and somebody is coming to one of them, so the weeks that count are the ones in step with
    /// the reference's. When that week has none of the new rule's days left, as when Fridays become
    /// every other Monday, the next week that has one is the first instead.
    /// </para>
    /// <para>
    /// A rule that names no weekday, or no day of the month, takes the reference's: it repeats on the
    /// day people already come.
    /// </para>
    /// </summary>
    /// <param name="rule">The new recurrence. Whether it has ended by then is the caller's to ask.</param>
    /// <param name="reference">The date to be in step with. Not before <paramref name="from"/>.</param>
    /// <param name="from">The first day the rule may have.</param>
    /// <param name="calledOff">
    /// Days somebody called off by hand. The rule does not start on one, or "five times" would be four.
    /// </param>
    /// <returns>Null when the rule never falls on a real date again.</returns>
    public static DateOnly? FirstInStep(
        RecurrenceRule rule, DateOnly reference, DateOnly from, IReadOnlySet<DateOnly> calledOff)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(calledOff);

        var earliest = PeriodOf(rule.Frequency, from);

        // The reference's own period first, and then every one from the earliest on.
        var inStep = Periods(rule.Frequency, earliest, step: 1)
            .Prepend(PeriodOf(rule.Frequency, reference))
            .Where(period => DaysIn(rule, reference, period).Any(date => date >= from))
            .Select(period => (int?)period)
            .FirstOrDefault();

        if (inStep is not { } counted)
        {
            return null;
        }

        return Periods(rule.Frequency, earliest + ((counted - earliest) % rule.Interval), rule.Interval)
            .SelectMany(period => DaysIn(rule, reference, period))
            .Where(date => date >= from && !calledOff.Contains(date))
            .Select(date => (DateOnly?)date)
            .FirstOrDefault();
    }

    /// <summary>
    /// The rule's dates, lazily, ignoring exceptions and every end condition but the walk bound.
    /// The caller applies <c>COUNT</c>, <c>UNTIL</c> and the horizon, so all three read in one place.
    /// <para>
    /// Dates before the start are skipped rather than emitted: a Monday-and-Thursday rule beginning
    /// on the Wednesday starts on the Thursday, not on the Monday that already passed.
    /// </para>
    /// </summary>
    private static IEnumerable<DateOnly> Dates(RecurrenceRule rule, DateOnly firstDate) =>
        Periods(rule.Frequency, PeriodOf(rule.Frequency, firstDate), rule.Interval)
            .SelectMany(period => DaysIn(rule, firstDate, period))
            .Where(date => date >= firstDate);

    /// <summary>
    /// Every so many periods from one on, as far as the walk goes. It stops short of the calendar's own
    /// last period, because every fifty-two years reaches the year 9999 well inside the bound.
    /// </summary>
    private static IEnumerable<int> Periods(RecurrenceFrequency frequency, int from, int step)
    {
        var last = PeriodOf(frequency, DateOnly.MaxValue);

        return Enumerable.Range(0, MaxPeriodsExamined)
            .Select(examined => from + (examined * step))
            .TakeWhile(period => period < last);
    }

    /// <summary>
    /// The day, week, month or year a date is in, numbered so that two of them can be subtracted. "Every
    /// two weeks" is a question about these numbers and not about dates.
    /// <para>
    /// <b>Weeks start on Monday</b> — the standard's default <c>WKST</c>, and the convention every
    /// place this platform operates in shares. It only matters for an interval above one, where it
    /// decides which weeks are "every other"; a Sunday-start convention would shift the whole
    /// pattern by a week for a fortnightly Sunday service. The calendar's day nought, 1 January of the
    /// year 1, is a Monday.
    /// </para>
    /// </summary>
    private static int PeriodOf(RecurrenceFrequency frequency, DateOnly date) => frequency switch
    {
        RecurrenceFrequency.Weekly => date.DayNumber / 7,
        RecurrenceFrequency.Monthly => (date.Year * 12) + date.Month - 1,
        RecurrenceFrequency.Yearly => date.Year,
        _ => date.DayNumber
    };

    /// <summary>
    /// The rule's days within one of those periods, in order. What the rule leaves open, the weekday or
    /// the day of the month or of the year, is the reference's.
    /// </summary>
    private static IEnumerable<DateOnly> DaysIn(RecurrenceRule rule, DateOnly reference, int period) =>
        rule.Frequency switch
        {
            RecurrenceFrequency.Weekly =>
                (rule.Weekdays.Count > 0 ? rule.Weekdays : [reference.DayOfWeek])
                    .Select(IsoDay)
                    .Order()
                    .Select(day => DateOnly.FromDayNumber((period * 7) + day - 1)),

            RecurrenceFrequency.Monthly => DaysInMonth(
                rule.MonthDays.Count > 0 ? rule.MonthDays : [reference.Day],
                year: period / 12,
                month: (period % 12) + 1),

            // 29 February in a common year. Skipped rather than moved: an anniversary on the 29th
            // is on the 29th, and a platform that silently moved it to the 28th would be wrong for
            // three years out of four in a way nobody would notice until it mattered.
            RecurrenceFrequency.Yearly => reference is { Month: 2, Day: 29 } && !DateTime.IsLeapYear(period)
                ? []
                : [new DateOnly(period, reference.Month, reference.Day)],

            _ => [DateOnly.FromDayNumber(period)]
        };

    private static IEnumerable<DateOnly> DaysInMonth(IReadOnlyList<int> monthDays, int year, int month)
    {
        var lengthOfMonth = DateTime.DaysInMonth(year, month);

        return monthDays
            .Select(day => day > 0 ? day : lengthOfMonth + day + 1)
            .Where(day => day >= 1 && day <= lengthOfMonth)
            .Distinct()
            .Order()
            .Select(day => new DateOnly(year, month, day));
    }

    /// <summary>
    /// <see cref="DayOfWeek"/> numbers Sunday as zero; ISO numbers it as seven. Every comparison in
    /// this file goes through here, because the off-by-one between the two is the likeliest bug in
    /// any recurrence implementation and it should exist in exactly one expression.
    /// </summary>
    private static int IsoDay(DayOfWeek day) => day == DayOfWeek.Sunday ? 7 : (int)day;
}
