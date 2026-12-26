using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// Where the new pattern of a series starts to count.
/// <para>
/// One series throughout: Tuesdays at seven in the evening in London, from 27 October 2026. It is
/// Wednesday 23 December, nine have been held, and the next one is on the 29th. Counted from October,
/// "every two weeks" has 22 December and 5 January, and calls off the one people are coming to next.
/// </para>
/// </summary>
public class PatternStartTests
{
    private const string London = "Europe/London";

    private static readonly DateOnly First = new(2026, 10, 27);
    private static readonly DateOnly Christmas = new(2026, 12, 25);
    private static readonly DateOnly Next = new(2026, 12, 29);
    private static readonly DateOnly TheOneAfter = new(2027, 1, 5);
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private static readonly SeriesSchedule Evenings = At(19);

    private static readonly RecurrenceRule EveryTwoWeeks = Weekly(every: 2);

    /// <summary><b>In step with the next date people are coming to</b>, and not with October.</summary>
    [Fact]
    public void Every_two_weeks_starts_with_the_next_date_people_are_coming_to() =>
        Start(EveryTwoWeeks).Should().Be(Next);

    /// <summary>A day the new pattern adds before that date is one of its dates.</summary>
    [Fact]
    public void Twice_a_week_starts_with_the_day_it_adds_before_the_next_date() =>
        Start(Weekly(every: 1, 2, 5)).Should().Be(Christmas);

    /// <summary>But not in a week that "every two weeks" leaves out.</summary>
    [Fact]
    public void Every_two_weeks_does_not_start_in_the_week_between() =>
        Start(Weekly(every: 2, 2, 5)).Should().Be(Next);

    /// <summary>From a date the organiser named, it counts from that one.</summary>
    [Fact]
    public void From_a_named_date_it_starts_there()
    {
        var named = new DateOnly(2027, 1, 12);

        Start(EveryTwoWeeks, named: named).Should().Be(named);

        // Mondays: the one before the named Tuesday belongs to the dates that are left alone.
        Start(Weekly(every: 1, 1), named: named).Should().Be(named.AddDays(6));
    }

    /// <summary>A named date that was held already leaves only what is still to come.</summary>
    [Fact]
    public void From_a_date_that_was_held_it_starts_with_the_next_one() =>
        Start(EveryTwoWeeks, named: new DateOnly(2026, 12, 15)).Should().Be(Next);

    /// <summary>A series that has not begun begins on its first date, however long that is.</summary>
    [Fact]
    public void Before_the_series_has_begun_it_starts_with_the_first_date() =>
        Start(EveryTwoWeeks, now: new DateTimeOffset(2026, 9, 1, 12, 0, 0, TimeSpan.Zero))
            .Should().Be(First);

    /// <summary>
    /// Today still counts while its date is to come, also when the change brings a time that has gone. Once
    /// today has no date, a time that has gone starts tomorrow.
    /// </summary>
    [Fact]
    public void Today_counts_while_its_date_is_still_to_come()
    {
        var noon = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        var daily = RecurrenceRule.Create(RecurrenceFrequency.Daily, 1).Value;

        Start(daily, time: At(9), now: noon).Should().Be(Next);

        Start(daily, time: At(9), now: noon.AddDays(1)).Should().Be(Next.AddDays(2));
        Start(daily, time: At(19), now: noon.AddDays(1)).Should().Be(Next.AddDays(1));
    }

    /// <summary>
    /// A date the organiser called off is not one people are coming to, and nothing starts on its day:
    /// "five times" would be four. One a changed pattern called off may be the start again.
    /// </summary>
    [Fact]
    public void A_day_called_off_by_hand_is_passed_over_and_one_a_pattern_left_is_not()
    {
        Start(Weekly(every: 1, 2), written: Tuesdays(Next, EventStatus.Cancelled, "The hall is closed"))
            .Should().Be(TheOneAfter);

        Start(Weekly(every: 1, 2), written: Tuesdays(Next, EventStatus.Cancelled, WrittenOccurrence.PatternChanged))
            .Should().Be(Next);

        // Left out when the series was made, so there never was a date on it.
        Start(Weekly(every: 1, 2), written: Tuesdays().Where(date => date.Day != Next), leftOut: SeriesExceptionReason.Skipped)
            .Should().Be(TheOneAfter);
    }

    /// <summary>
    /// Held from seven on, and at eight the series moves to nine. Today is over: "five times" would be four.
    /// </summary>
    [Fact]
    public void Today_does_not_count_once_its_date_was_held() =>
        Start(Weekly(every: 1, 2), now: new DateTimeOffset(2026, 12, 29, 20, 0, 0, TimeSpan.Zero), time: At(21))
            .Should().Be(TheOneAfter);

    /// <summary>
    /// A date that was moved is still the one the series gave its day, though the series leaves that day out.
    /// </summary>
    [Fact]
    public void A_date_that_was_moved_counts_with_the_day_it_was_given()
    {
        var moved = Tuesdays()
            .Select(date => date.Day == Next
                ? date with { OriginalStartsAt = date.StartsAt, StartsAt = date.StartsAt.AddDays(10) }
                : date);

        Start(EveryTwoWeeks, written: moved, leftOut: SeriesExceptionReason.Moved).Should().Be(Next);
    }

    /// <summary>
    /// One moved here from a day that has gone is not the next date. A pattern in step with its day would
    /// start in the past.
    /// </summary>
    [Fact]
    public void A_date_moved_here_from_a_day_that_has_gone_is_not_the_next_one()
    {
        var held = new DateOnly(2026, 12, 15);
        var moved = Tuesdays()
            .Select(date => date.Day == held
                ? date with { OriginalStartsAt = date.StartsAt, StartsAt = date.StartsAt.AddDays(20) }
                : date);

        Start(EveryTwoWeeks, written: moved).Should().Be(Next);
    }

    /// <summary>
    /// After "this and future from 12 January" the series' first date is in January, and the dates before
    /// it are still there. A change to the entire series starts with those.
    /// </summary>
    [Fact]
    public void The_entire_series_has_the_dates_from_before_its_present_pattern()
    {
        var series = Series(Weekly(every: 1), new DateOnly(2027, 1, 12));

        PatternStart.For(series, EveryTwoWeeks, Evenings, named: null, [.. Tuesdays()], Now)
            .Should().Be(Next);
    }

    /// <summary>
    /// "Five times, every two weeks", all held. Ten more go on in step: the next would have been on
    /// 5 January.
    /// </summary>
    [Fact]
    public void A_series_with_no_date_left_goes_on_in_step_with_the_last_ones()
    {
        var series = Series(
            RecurrenceRule.Create(
                RecurrenceFrequency.Weekly, 2, endKind: RecurrenceEndKind.AfterCount, count: 5).Value,
            First);

        var held = Tuesdays().Where(date =>
            date.StartsAt < Now && (date.Day.DayNumber - First.DayNumber) % 14 == 0);

        PatternStart.For(series, Weekly(every: 2, 2), Evenings, named: null, [.. held], Now)
            .Should().Be(TheOneAfter);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static DateOnly? Start(
        RecurrenceRule pattern,
        DateOnly? named = null,
        SeriesSchedule? time = null,
        IEnumerable<WrittenOccurrence>? written = null,
        DateTimeOffset? now = null,
        string? leftOut = null)
    {
        var series = Series(Weekly(every: 1), First);

        if (leftOut is not null)
        {
            series.AddException(Next, leftOut, Now);
        }

        return PatternStart.For(
            series,
            pattern,
            time ?? Evenings,
            named,
            [.. written ?? Tuesdays()],
            now ?? Now);
    }

    /// <summary>Half a year of Tuesdays, one of them as told.</summary>
    private static IEnumerable<WrittenOccurrence> Tuesdays(
        DateOnly? except = null, EventStatus status = EventStatus.Published, string? reason = null) =>
        Enumerable.Range(0, 26)
            .Select(week => First.AddDays(7 * week))
            .Select(day => new WrittenOccurrence(
                Evenings.ToStart(day),
                OriginalStartsAt: null,
                London,
                day == except ? status : EventStatus.Published,
                day == except ? reason : null,
                IsDeleted: false));

    private static SeriesSchedule At(int hour) =>
        SeriesSchedule.Create(First, new TimeOnly(hour, 0), 120, London).Value;

    private static RecurrenceRule Weekly(int every, params int[] on) =>
        RecurrenceRule.Create(RecurrenceFrequency.Weekly, every, on).Value;

    private static EventSeries Series(RecurrenceRule rule, DateOnly firstDate) =>
        EventSeries.Draft(
            EventSeriesId.New(),
            organizationId: null,
            UserId.From(Guid.NewGuid()),
            CommunityLifeTitle.Create("Choir practice").Value,
            CommunityLifeSlug.FromText("choir-practice"),
            CommunityLifeDescription.Create("Every Tuesday evening.", null).Value,
            "community-meeting",
            rule,
            Evenings.StartingOn(firstDate),
            CommunityLifeLocationContext.Create("GB", null, "London").Value,
            EventVenue.Create(name: "Community Hall").Value,
            EventAttendanceMode.InPerson,
            Now).Value;
}
