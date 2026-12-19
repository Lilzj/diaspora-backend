using Diaspora.SharedKernel.Text;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.SharedKernel;

/// <summary>
/// The server's dates in the house's words, the same as the app's <c>date-words.test.ts</c> where
/// the two meet (owner, 19 Dec 2026).
/// </summary>
public sealed class DateWordsTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    [Theory]
    [InlineData(2026, 12, 16, "16 Dec")]
    [InlineData(2025, 12, 16, "16 Dec 2025")]
    [InlineData(2027, 1, 2, "2 Jan 2027")]
    [InlineData(2026, 9, 1, "1 Sep")]
    public void A_date_drops_its_year_only_in_todays(int year, int month, int day, string words) =>
        DateWords.Date(new DateOnly(year, month, day), Today).Should().Be(words);

    [Fact]
    public void A_date_without_today_always_carries_its_year() =>
        DateWords.Date(new DateOnly(2026, 12, 16)).Should().Be("16 Dec 2026");

    [Fact]
    public void A_date_can_lead_with_its_weekday() =>
        DateWords.Date(new DateOnly(2026, 12, 23), Today, weekday: true).Should().Be("Wed 23 Dec");

    [Theory]
    [InlineData(18, 0, "18:00")]
    [InlineData(9, 5, "09:05")]
    [InlineData(0, 0, "00:00")]
    public void A_time_is_on_the_24_hour_clock(int hour, int minute, string words) =>
        DateWords.Time(new TimeOnly(hour, minute)).Should().Be(words);

    [Fact]
    public void A_moment_reads_as_an_event_does_in_the_app()
    {
        var moment = new DateTime(2026, 12, 23, 18, 0, 0);

        DateWords.DateAndTime(moment, Today).Should().Be("Wed 23 Dec · 18:00");
        DateWords.DateAndTime(moment).Should().Be("Wed 23 Dec 2026 · 18:00");
        DateWords.DateAndTime(moment, Today, weekday: false).Should().Be("23 Dec · 18:00");
    }

    [Theory]
    [InlineData(2026, 12, 23, 2026, 12, 25, "23–25 Dec")]
    [InlineData(2026, 11, 30, 2026, 12, 2, "30 Nov – 2 Dec")]
    [InlineData(2026, 12, 30, 2027, 1, 2, "30 Dec 2026 – 2 Jan 2027")]
    [InlineData(2027, 3, 1, 2027, 3, 4, "1–4 Mar 2027")]
    [InlineData(2026, 12, 23, 2026, 12, 23, "23 Dec")]
    public void A_range_reads_as_the_apps_ranges_do(int fy, int fm, int fd, int ty, int tm, int td, string words) =>
        DateWords.Range(new DateOnly(fy, fm, fd), new DateOnly(ty, tm, td), Today).Should().Be(words);

    [Fact]
    public void A_range_without_today_carries_its_year_once() =>
        DateWords.Range(new DateOnly(2026, 10, 19), new DateOnly(2026, 11, 17)).Should().Be("19 Oct – 17 Nov 2026");

    [Fact]
    public void A_month_is_its_short_name_and_year() =>
        DateWords.Month(2025, 11).Should().Be("Nov 2025");

    [Fact]
    public void The_words_do_not_follow_the_threads_culture()
    {
        var before = Thread.CurrentThread.CurrentCulture;

        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("fr-FR");

            DateWords.DateAndTime(new DateTime(2026, 12, 23, 18, 0, 0), Today).Should().Be("Wed 23 Dec · 18:00");
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = before;
        }
    }
}
