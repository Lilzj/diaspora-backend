using System.Globalization;

namespace Diaspora.SharedKernel.Text;

/// <summary>
/// Dates in the house's words: the server's copy of the app's <c>src/lib/domain/date-words.ts</c>
/// (owner, 19 Dec 2026). "16 Dec", "16 Dec 2025" in another year, "Wed 23 Dec · 18:00", "23–25 Dec".
/// <para>
/// <b>Fixed English words, never a culture's.</b> The app is written in English, and a culture's
/// date patterns are not fixed text: "D" in en-US gave members "Thursday, March 14, 2026", and the
/// same day reached others as "14 March 2026", "2026-12-25 00:00:00Z" and "20 Dec 2026, 18:00".
/// </para>
/// <para>
/// <b>The year, when the reader might need it.</b> Given <c>today</c>, a date in the same year drops
/// its year, as the app's do. Without it the year is always written: text the server sends (a
/// deadline in a notice, an invoice, the end of a series) is often read long after it was written.
/// </para>
/// <para>
/// <b>The 24-hour clock.</b> The app follows the phone's 12- or 24-hour setting; the server cannot
/// see it, so it writes "18:00", the house's words on a 24-hour phone.
/// </para>
/// </summary>
public static class DateWords
{
    private static readonly string[] Months =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    private static readonly string[] Weekdays = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary>"16 Dec 2026"; "16 Dec" when <paramref name="today"/> is in the same year; "Wed 16 Dec" with the weekday.</summary>
    public static string Date(DateOnly date, DateOnly? today = null, bool weekday = false)
    {
        var words = weekday ? $"{Weekdays[(int)date.DayOfWeek]} {DayAndMonth(date)}" : DayAndMonth(date);

        return date.Year == today?.Year ? words : $"{words} {Number(date.Year)}";
    }

    /// <summary>"16 Dec": a day of the year, as in "every year on 16 Dec".</summary>
    public static string DayAndMonth(DateOnly date) => $"{Number(date.Day)} {Months[date.Month - 1]}";

    /// <summary>"18:00".</summary>
    public static string Time(TimeOnly time) => time.ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"Wed 23 Dec 2026 · 18:00"; the year dropped when <paramref name="today"/> is in the same year.</summary>
    public static string DateAndTime(DateTime local, DateOnly? today = null, bool weekday = true) =>
        $"{Date(DateOnly.FromDateTime(local), today, weekday)} · {Time(TimeOnly.FromDateTime(local))}";

    /// <summary>
    /// When something happens, inside a sentence: "today at 18:00", "tomorrow at 09:00", or
    /// "on Wed 23 Dec at 18:00" (19 Dec 2026).
    /// <para>
    /// <b>"Today" is the reader's, so only a caller that knows when the sentence is read may say it.</b>
    /// A notice is written when its event happens and read later: "Viewing today" was written when the
    /// viewing was booked and arrived the evening before one at 01:00. <paramref name="readDay"/> is the
    /// day the reader sees it; without one, the day is written as a date. <paramref name="today"/>
    /// decides only the year, as in <see cref="Date"/>.
    /// </para>
    /// </summary>
    public static string When(DateTime local, DateOnly? today = null, DateOnly? readDay = null)
    {
        var day = DateOnly.FromDateTime(local);
        var time = Time(TimeOnly.FromDateTime(local));

        if (readDay is { } read)
        {
            if (day == read)
            {
                return $"today at {time}";
            }

            if (day == read.AddDays(1))
            {
                return $"tomorrow at {time}";
            }
        }

        return $"on {Date(day, readDay ?? today, weekday: true)} at {time}";
    }

    /// <summary>
    /// "23–25 Dec 2026", "30 Nov – 2 Dec 2026", "30 Dec 2026 – 2 Jan 2027"; the year dropped when both
    /// ends are in <paramref name="today"/>'s year. One day reads as <see cref="Date"/>.
    /// </summary>
    public static string Range(DateOnly from, DateOnly to, DateOnly? today = null)
    {
        if (from.Year != to.Year)
        {
            return $"{DayAndMonth(from)} {Number(from.Year)} – {DayAndMonth(to)} {Number(to.Year)}";
        }

        var year = from.Year == today?.Year ? string.Empty : $" {Number(from.Year)}";

        if (from.Month != to.Month)
        {
            return $"{DayAndMonth(from)} – {DayAndMonth(to)}{year}";
        }

        return from.Day != to.Day
            ? $"{Number(from.Day)}–{Number(to.Day)} {Months[from.Month - 1]}{year}"
            : Date(from, today);
    }

    /// <summary>"Nov 2025".</summary>
    public static string Month(int year, int month) => $"{Months[month - 1]} {Number(year)}";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
