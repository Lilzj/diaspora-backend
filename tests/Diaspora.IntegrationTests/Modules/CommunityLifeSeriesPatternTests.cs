using System.Globalization;
using System.Net;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A changed pattern on a repeating event keeps people on the days they chose (24 Dec 2026).
/// <para>
/// Dates used to be matched to a new pattern by their number, counted from the series' first date. Eight weeks into a
/// weekly series, "every two weeks" moved the next date ten weeks on with everybody still on it, and "twice a week"
/// moved it into the past. So these tests start eight weeks in, and somebody is going.
/// </para>
/// </summary>
[Collection(EmailCollection.Name)]
public sealed class CommunityLifeSeriesPatternTests : IdentityTestCore<EmailRecordingWebApplicationFactory>
{
    private const string PatternChanged = "The repeating event's pattern changed.";

    public CommunityLifeSeriesPatternTests(EmailRecordingWebApplicationFactory factory) : base(factory) { }

    // ── A new pattern ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_two_weeks_keeps_people_on_their_day_and_calls_off_the_weeks_between()
    {
        var world = await EightWeeksInAsync(9, 10, 11);
        var held = await HeldAsync(world);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });

        await KeepsTheirDateAsync(world, 9);
        await IsToldItIsOffAsync(world, 10);
        await KeepsTheirDateAsync(world, 11);

        (await DaysToComeAsync(world)).Should().Equal(Every(14, from: world.Week(9)),
            "the pattern counts from the next date, and not from the first one eight weeks ago");
        (await HeldAsync(world)).Should().Equal(held, "what has been held is not touched");
    }

    [Fact]
    public async Task Twice_a_week_moves_nobody_and_adds_the_second_day()
    {
        var world = await EightWeeksInAsync(9, 10, 26);
        var held = await HeldAsync(world);
        var second = world.First.AddDays(3).DayOfWeek;

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(1, null, world.Weekday, second) });

        await KeepsTheirDateAsync(world, 9);
        await KeepsTheirDateAsync(world, 10);
        await KeepsTheirDateAsync(world, 26);

        (await DaysToComeAsync(world)).Should().Equal(
            Days(from: Today(), day => day.DayOfWeek == world.Weekday || day.DayOfWeek == second));
        (await HeldAsync(world)).Should().Equal(held, "nothing is written or moved into the past");
        (await Factory.DatesAsync(world.Series)).Should().OnlyContain(row => !row.IsOff);
    }

    [Fact]
    public async Task This_and_future_counts_from_the_named_date_and_leaves_the_ones_before_it()
    {
        var world = await EightWeeksInAsync(9, 10, 11, 12);

        await world.ChangeAsync(new
        {
            scope = "ThisAndFuture",
            occurrenceId = world.Going[11].Date.Id,
            recurrence = Weekly(2, null, world.Weekday)
        });

        await KeepsTheirDateAsync(world, 9);
        await KeepsTheirDateAsync(world, 10);
        await KeepsTheirDateAsync(world, 11);
        await IsToldItIsOffAsync(world, 12);

        (await DaysToComeAsync(world)).Should().Equal([world.Week(9), world.Week(10), .. Every(14, from: world.Week(11))]);
    }

    [Fact]
    public async Task A_number_of_times_counts_from_the_change()
    {
        var world = await EightWeeksInAsync(9, 19);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, 5, world.Weekday) });

        await KeepsTheirDateAsync(world, 9);
        await IsToldItIsOffAsync(world, 19);

        await Factory.WriteFurtherDatesAsync();

        (await DaysToComeAsync(world)).Should().Equal(
            world.Week(9), world.Week(11), world.Week(13), world.Week(15), world.Week(17));

        // A fortnight later the same rule goes along with new words. That is no change, and starts no new count.
        MoveTo(world.Week(11).AddDays(-1), new TimeOnly(12, 0));
        await world.ChangeAsync(new { scope = "EntireSeries", title = "Choir practice", recurrence = Weekly(2, 5, world.Weekday) });

        (await DaysToComeAsync(world)).Should().Equal(world.Week(11), world.Week(13), world.Week(15), world.Week(17));
    }

    [Fact]
    public async Task A_series_that_has_not_begun_still_begins_on_its_first_date()
    {
        var people = await PeopleAsync(3);
        MoveTo(TomorrowInLondon, new TimeOnly(12, 0));

        var first = Today().AddDays(30);
        var world = await GoingAsync(
            people, await people[0].SeriesAsync(first, Weekly(1, null, first.DayOfWeek)), first, 1, 2);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });

        await KeepsTheirDateAsync(world, 1);
        await IsToldItIsOffAsync(world, 2);
        (await DaysToComeAsync(world)).Should().Equal(Every(14, from: first));
    }

    // ── A new clock time ────────────────────────────────────────────────────────────────────────

    /// <summary>In New York, where a date at nine in the evening is the next day in UTC.</summary>
    [Fact]
    public async Task A_new_time_moves_each_date_within_its_own_day_with_a_new_pattern_or_without()
    {
        var world = await EightWeeksInAsync([9, 10, 11], "America/New_York", "21:00:00");

        await world.ChangeAsync(new { scope = "EntireSeries", startTime = "20:30:00" });

        await MovesWithinTheirDayAsync(world, 9, new TimeOnly(20, 30));
        await MovesWithinTheirDayAsync(world, 10, new TimeOnly(20, 30));
        (await DaysToComeAsync(world)).Should().Equal(Every(7, from: world.Week(9)));

        await world.ChangeAsync(new
        {
            scope = "EntireSeries",
            startTime = "22:15:00",
            recurrence = Weekly(2, null, world.Weekday)
        });

        await MovesWithinTheirDayAsync(world, 9, new TimeOnly(22, 15));
        await MovesWithinTheirDayAsync(world, 11, new TimeOnly(22, 15));
        (await Factory.ToldAsync(world.Going[10].Date.Id, world.Going[10].Person.Id)).Should().Contain("events.cancelled");
        (await DaysToComeAsync(world)).Should().Equal(Every(14, from: world.Week(9)));
    }

    /// <summary>At noon on the day of a date that starts at seven, to a time that was at nine this morning.</summary>
    [Fact]
    public async Task A_date_later_today_stays_when_the_new_time_has_gone()
    {
        var world = await EightWeeksInAsync(9, 10, 11);
        MoveTo(world.Week(9), new TimeOnly(12, 0));

        await world.ChangeAsync(new
        {
            scope = "EntireSeries",
            startTime = "09:00:00",
            recurrence = Weekly(2, null, world.Weekday)
        });

        await KeepsTheirDateAsync(world, 9);
        await IsToldItIsOffAsync(world, 10);
        await MovesWithinTheirDayAsync(world, 11, new TimeOnly(9, 0));
        (await DaysToComeAsync(world)).Should().Equal(Every(14, from: world.Week(9)));
    }

    // ── What the organiser did to one date ──────────────────────────────────────────────────────

    [Fact]
    public async Task Dates_called_off_moved_or_edited_on_their_own_stay_as_they_are()
    {
        var world = await EightWeeksInAsync(9, 10, 11, 12, 15);
        var (calledOff, moved, edited) = (world.Going[10].Date.Id, world.Going[11].Date.Id, world.Going[12].Date.Id);
        var dayAfter = world.Week(11).AddDays(1);

        await world.Organiser.SaveDateAsync(calledOff, new { status = "Cancelled", reason = "The hall is closed." });
        await world.Organiser.SaveDateAsync(moved, new { date = dayAfter.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });
        await world.ChangeAsync(new { scope = "ThisOccurrence", occurrenceId = edited, title = "An evening with a guest" });

        var before = await OfAsync(world, calledOff, moved, edited);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });
        await Factory.WriteFurtherDatesAsync();

        (await OfAsync(world, calledOff, moved, edited)).Should().Equal(before);
        (await StatusOfAnswerAsync(world, 11)).Should().Be(RsvpStatus.Going);
        (await StatusOfAnswerAsync(world, 12)).Should().Be(RsvpStatus.Going, "week 12 is not in the pattern, and it was set by hand");

        await KeepsTheirDateAsync(world, 9);
        await KeepsTheirDateAsync(world, 15);

        (await DaysToComeAsync(world)).Should().Equal(
            [world.Week(9), dayAfter, world.Week(12), .. Every(14, from: world.Week(13))],
            "the day a date was moved away from is not filled again, and neither is the one called off");
    }

    /// <summary>The same for a date changed on its own page, which uses the event's routes and not the series'.</summary>
    [Fact]
    public async Task A_date_changed_as_an_event_of_its_own_is_left_alone_by_the_next_save_of_the_series()
    {
        var world = await EightWeeksInAsync([9, 10, 11, 12, 13, 14], capacity: 40);
        var own = new[] { 10, 11, 12, 13 }.Select(week => world.Going[week].Date).ToArray();
        var organiser = world.Organiser;

        await organiser.SaveEventAsync(HttpMethod.Patch, $"{own[0].Id}", new { title = "An evening with a guest" });
        await organiser.SaveEventAsync(HttpMethod.Put, $"{own[1].Id}/capacity", new { capacity = 12 });
        await organiser.SaveEventAsync(HttpMethod.Post, $"{own[2].Id}/location", new
        {
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "The library", addressLine1 = "3 High Street" }
        });
        await organiser.SaveEventAsync(HttpMethod.Post, $"{own[3].Id}/schedule", new
        {
            startsAt = own[3].StartsAt.AddDays(1),
            endsAt = own[3].StartsAt.AddDays(1).AddHours(2)
        });

        // The same words again are not a change, so this one is still the series' to save.
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{world.Going[14].Date.Id}", new { title = world.Going[14].Date.Title });

        var before = await OfAsync(world, [.. own.Select(date => date.Id)]);

        await world.ChangeAsync(new
        {
            scope = "EntireSeries",
            title = "Choir practice for everybody",
            capacity = 60,
            startTime = "18:00:00",
            venue = new { name = "The town hall", addressLine1 = "9 High Street" }
        });

        (await OfAsync(world, [.. own.Select(date => date.Id)])).Should().Equal(before);

        foreach (var week in new[] { 9, 14 })
        {
            (await DateAsync(world, week)).Should().Be(world.Going[week].Date with
            {
                Title = "Choir practice for everybody",
                Places = 60,
                Venue = "The town hall",
                Time = new TimeOnly(18, 0),
                StartsAt = world.Going[week].Date.StartsAt.AddHours(-1)
            });
        }

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });

        (await OfAsync(world, [.. own.Select(date => date.Id)])).Should().Equal(before);
        (await DaysToComeAsync(world)).Should().Equal(
            [world.Week(9), world.Week(10), world.Week(11), world.Week(12), world.Week(13).AddDays(1), .. Every(14, from: world.Week(15))],
            "a date moved from its own page leaves its day empty too");
    }

    /// <summary>
    /// A date edited before such dates were marked cannot be told from the others, so a new pattern on its own
    /// must not write the series' words over any date.
    /// </summary>
    [Fact]
    public async Task A_new_pattern_alone_leaves_the_words_of_every_date()
    {
        var world = await EightWeeksInAsync(9, 11);
        var edited = world.Going[11].Date.Id;
        await world.Organiser.SaveEventAsync(HttpMethod.Patch, $"{edited}", new { title = "An evening with a guest" });
        await Factory.ReadAsync(db => db.Set<CommunityEvent>().Where(row => row.Id == CommunityEventId.From(edited))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.IsSeriesException, false)));
        var before = await OfAsync(world, edited);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });

        (await OfAsync(world, edited)).Should().Equal(before);
    }

    // ── Saving again, and the job that writes further dates ─────────────────────────────────────

    [Fact]
    public async Task The_job_that_writes_further_dates_neither_repeats_nor_skips_one_afterwards()
    {
        var world = await EightWeeksInAsync(9, 10);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });
        var changed = await Factory.DatesAsync(world.Series);

        await Factory.WriteFurtherDatesAsync();
        await Factory.WriteFurtherDatesAsync();

        (await Factory.DatesAsync(world.Series)).Should().Equal(changed, "the change wrote everything there was to write");

        // A month later, when the server looks a month further ahead.
        MoveTo(Today().AddDays(30), new TimeOnly(12, 0));
        await Factory.WriteFurtherDatesAsync();
        await Factory.WriteFurtherDatesAsync();

        (await DaysToComeAsync(world)).Should().Equal(Every(14, from: world.Week(13)));
        (await Factory.DatesAsync(world.Series)).Select(row => row.Number).Should().OnlyHaveUniqueItems();
        await KeepsTheirDateAsync(world, 9);
    }

    [Fact]
    public async Task A_day_called_off_by_one_change_comes_back_as_a_new_date_with_the_next()
    {
        var world = await EightWeeksInAsync(9, 10);

        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });
        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(1, null, world.Weekday) });
        await Factory.WriteFurtherDatesAsync();

        await KeepsTheirDateAsync(world, 9);
        await IsToldItIsOffAsync(world, 10);

        (await DaysToComeAsync(world)).Should().Equal(Every(7, from: world.Week(9)));
        (await Factory.DatesAsync(world.Series)).Single(row => row.Day == world.Week(10) && !row.IsOff).Going
            .Should().Be(0, "whoever was told that it is off is not signed up again");
    }

    [Fact]
    public async Task Saving_the_words_after_a_new_pattern_calls_nothing_off()
    {
        var world = await EightWeeksInAsync(9, 12);
        await world.ChangeAsync(new { scope = "ThisOccurrence", occurrenceId = world.Going[12].Date.Id, title = "An evening with a guest" });
        await world.ChangeAsync(new { scope = "EntireSeries", recurrence = Weekly(2, null, world.Weekday) });
        var before = await Factory.DatesAsync(world.Series);

        await world.ChangeAsync(new { scope = "EntireSeries", title = "Choir practice for everybody" });

        var now = Factory.Clock.UtcNow;
        (await Factory.DatesAsync(world.Series)).Should().Equal(before.Select(row =>
            row.IsOff || row.StartsAt < now || row.Id == world.Going[12].Date.Id
                ? row
                : row with { Title = "Choir practice for everybody" }));
        (await StatusOfAnswerAsync(world, 9)).Should().Be(RsvpStatus.Going);
        (await StatusOfAnswerAsync(world, 12)).Should().Be(RsvpStatus.Going);
    }

    /// <summary>A new date in the middle has a higher number than the ones after it.</summary>
    [Fact]
    public async Task The_page_of_dates_is_in_the_order_of_the_calendar_after_a_change()
    {
        var world = await EightWeeksInAsync(9);

        await world.ChangeAsync(new
        {
            scope = "EntireSeries",
            recurrence = Weekly(1, null, world.Weekday, world.First.AddDays(3).DayOfWeek)
        });

        var dates = (await Factory.DatesAsync(world.Series)).ConvertAll(row => (row.Id, row.StartsAt));

        (await world.Organiser.PagedDatesAsync(world.Series, limit: 7)).Should().Equal(dates, "each date is served once, soonest first");
    }

    /// <summary>
    /// Nobody changed this one. The job wrote sixty dates at a time and recorded one more as written, so a daily event
    /// lost a day at the end of every batch but the first.
    /// </summary>
    [Fact]
    public async Task A_daily_series_has_every_day_when_it_takes_more_than_one_pass_to_write()
    {
        var people = await PeopleAsync(1);
        MoveTo(TomorrowInLondon, new TimeOnly(12, 0));
        var first = Today().AddDays(1);
        var series = await people[0].SeriesAsync(first, Daily);

        for (var pass = 0; pass < 3; pass++)
        {
            await Factory.WriteFurtherDatesAsync();
        }

        (await Factory.DatesAsync(series)).Select(row => row.Day).Should().Equal(Every(1, from: first));
    }

    // ── A limit on places ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_limit_on_places_can_be_taken_away()
    {
        var world = await EightWeeksInAsync([9, 10], capacity: 20);

        // An app that knows nothing about it leaves the limit out, or sends null.
        await world.ChangeAsync(new { scope = "EntireSeries", title = "Choir practice for everybody", capacity = (int?)null });
        (await PlacesAsync(world)).Should().OnlyContain(places => places == 20);

        var saved = await world.ChangeAsync(new { scope = "EntireSeries", clearCapacity = true });

        (saved.TryGetProperty("capacity", out var limit) && limit.ValueKind != JsonValueKind.Null).Should().BeFalse();
        (await PlacesAsync(world)).Should().OnlyContain(places => places == null);
        (await HeldAsync(world)).Should().OnlyContain(row => row.Places == 20, "a date that was held had its limit");
        (await StatusOfAnswerAsync(world, 9)).Should().Be(RsvpStatus.Going);

        await world.ChangeAsync(new { scope = "EntireSeries", capacity = 30, clearCapacity = false });
        (await PlacesAsync(world)).Should().OnlyContain(places => places == 30);

        // On one date only.
        await world.ChangeAsync(new { scope = "ThisOccurrence", occurrenceId = world.Going[10].Date.Id, clearCapacity = true });
        (await DateAsync(world, 10)).Places.Should().BeNull();
        (await DateAsync(world, 9)).Places.Should().Be(30);
    }

    [Theory]
    [InlineData("EntireSeries")]
    [InlineData("ThisOccurrence")]
    public async Task A_limit_and_no_limit_together_are_refused(string scope)
    {
        var world = await EightWeeksInAsync([9], capacity: 20);
        var date = world.Going[9].Date.Id;

        foreach (var change in new object[]
                 {
                     new { scope, occurrenceId = date, title = "Not saved", capacity = 30, clearCapacity = true },
                     new { scope, occurrenceId = date, title = "Not saved", capacity = 0 }
                 })
        {
            var refused = await world.Organiser.TrySaveSeriesAsync(world.Series, change);

            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync());
        }

        await KeepsTheirDateAsync(world, 9);
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Somebody going to one date, and the date as it was when they had answered.</summary>
    private sealed record Guest(ListingPerson Person, SeriesDateRow Date);

    private sealed record World(
        ListingPerson Organiser, Guid Series, DateOnly First, Dictionary<int, Guest> Going)
    {
        public DayOfWeek Weekday => First.DayOfWeek;

        /// <summary>The day of a date, counted in weeks from the first, which is one.</summary>
        public DateOnly Week(int number) => First.AddDays(7 * (number - 1));

        public Task<JsonElement> ChangeAsync(object change) => Organiser.SaveSeriesAsync(Series, change);
    }

    private Task<World> EightWeeksInAsync(params int[] going) => EightWeeksInAsync(going, London);

    /// <summary>
    /// A weekly series with eight dates held and the ninth three days away, and somebody going to each of the dates
    /// named. Announced and answered eight weeks ago, because a date that is over when it is written is never announced.
    /// </summary>
    private async Task<World> EightWeeksInAsync(
        int[] going, string zone = London, string time = "19:00:00", int? capacity = null)
    {
        _zone = zone;

        var people = await PeopleAsync(going.Length + 1);
        MoveTo(TomorrowInLondon, new TimeOnly(12, 0));

        var first = Today().AddDays(1);
        var series = await people[0].SeriesAsync(first, Weekly(1, null, first.DayOfWeek), time, zone, capacity);
        var world = await GoingAsync(people, series, first, going);

        MoveTo(world.Week(9).AddDays(-3), new TimeOnly(12, 0));

        return world;
    }

    private async Task<World> GoingAsync(List<ListingPerson> people, Guid series, DateOnly first, params int[] going)
    {
        var world = new World(people[0], series, first, new Dictionary<int, Guest>());
        var dates = await Factory.DatesAsync(series);
        var chosen = going.Select(week => dates.Single(row => row.Day == world.Week(week)).Id).ToArray();

        for (var guest = 0; guest < going.Length; guest++)
        {
            await people[guest + 1].AnswerAsync(chosen[guest]);
        }

        await Factory.DrainOutboxAsync();
        dates = await Factory.DatesAsync(series);

        return world with
        {
            Going = going.Select((week, guest) => (week, guest)).ToDictionary(
                pair => pair.week,
                pair => new Guest(people[pair.guest + 1], dates.Single(row => row.Id == chosen[pair.guest])))
        };
    }

    /// <summary>Signed in before the clock moves, because a token is checked against the machine's own time.</summary>
    private async Task<List<ListingPerson>> PeopleAsync(int count)
    {
        var people = new List<ListingPerson>();

        for (var person = 0; person < count; person++)
        {
            people.Add(Factory.Person((await RegisterVerifiedMemberAsync()).Auth));
        }

        return people;
    }

    // The days, in the zone of the series. Every test runs from noon, so that no test crosses midnight.

    private string _zone = London;

    private static DateOnly TomorrowInLondon => LocalDate(DateTimeOffset.UtcNow, London).AddDays(1);

    private DateOnly Today() => LocalDate(Factory.Clock.UtcNow, _zone);

    private static DateOnly LocalDate(DateTimeOffset moment, string zone) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(moment, TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);

    private void MoveTo(DateOnly day, TimeOnly time)
    {
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);

        Factory.Clock.MoveTo(new DateTimeOffset(
            local, TimeZoneInfo.FindSystemTimeZoneById(_zone).GetUtcOffset(local)));
    }

    /// <summary>The days from one on that a pattern has, as far ahead as the server writes dates.</summary>
    private List<DateOnly> Days(DateOnly from, Func<DateOnly, bool> has)
    {
        var last = DateOnly.FromDateTime(Factory.Clock.UtcNow.UtcDateTime).AddDays(180);

        return Enumerable.Range(0, last.DayNumber - from.DayNumber + 1).Select(from.AddDays).Where(has).ToList();
    }

    private List<DateOnly> Every(int days, DateOnly from) =>
        Days(from, day => (day.DayNumber - from.DayNumber) % days == 0);

    private async Task<List<DateOnly>> DaysToComeAsync(World world)
    {
        var now = Factory.Clock.UtcNow;

        return (await Factory.DatesAsync(world.Series))
            .Where(row => !row.IsOff && row.StartsAt >= now)
            .Select(row => row.Day)
            .ToList();
    }

    private async Task<List<SeriesDateRow>> HeldAsync(World world)
    {
        var now = Factory.Clock.UtcNow;

        return (await Factory.DatesAsync(world.Series)).Where(row => row.StartsAt < now).ToList();
    }

    private async Task<List<int?>> PlacesAsync(World world)
    {
        var now = Factory.Clock.UtcNow;

        return (await Factory.DatesAsync(world.Series)).Where(row => row.StartsAt >= now).Select(row => row.Places).ToList();
    }

    private async Task<List<SeriesDateRow>> OfAsync(World world, params Guid[] dates) =>
        (await Factory.DatesAsync(world.Series)).Where(row => dates.Contains(row.Id)).ToList();

    private async Task<SeriesDateRow> DateAsync(World world, int week) =>
        (await OfAsync(world, world.Going[week].Date.Id)).Single();

    private async Task<RsvpStatus?> StatusOfAnswerAsync(World world, int week)
    {
        var guest = world.Going[week];

        return (await Factory.AnswerOfAsync(guest.Date.Id, guest.Person.Id))?.Status;
    }

    /// <summary>The same date on the same day at the same time, with their place on it, and nothing to tell them.</summary>
    private async Task KeepsTheirDateAsync(World world, int week)
    {
        var guest = world.Going[week];

        (await DateAsync(world, week)).Should().Be(guest.Date);
        (await StatusOfAnswerAsync(world, week)).Should().Be(RsvpStatus.Going);
        (await Factory.ToldAsync(guest.Date.Id, guest.Person.Id)).Should().BeEmpty();
    }

    private async Task MovesWithinTheirDayAsync(World world, int week, TimeOnly time)
    {
        var guest = world.Going[week];
        var date = await DateAsync(world, week);

        date.Should().Be(guest.Date with { Time = time, StartsAt = date.StartsAt });
        (await StatusOfAnswerAsync(world, week)).Should().Be(RsvpStatus.Going);
        (await Factory.ToldAsync(guest.Date.Id, guest.Person.Id)).Should().Contain("events.updated");
    }

    /// <summary>Called off where it was, everybody's place given back, and the person going told once.</summary>
    private async Task IsToldItIsOffAsync(World world, int week)
    {
        var guest = world.Going[week];

        (await DateAsync(world, week)).Should().Be(
            guest.Date with { Status = EventStatus.Cancelled, Reason = PatternChanged, Going = 0 });

        var answer = await Factory.AnswerOfAsync(guest.Date.Id, guest.Person.Id);
        answer!.Status.Should().Be(RsvpStatus.Cancelled);
        answer.DeclineReason.Should().Be(RsvpDeclineReason.EventCancelled, "it is no mark against them");

        (await Factory.ToldAsync(guest.Date.Id, guest.Person.Id)).Should().Equal("events.cancelled");
    }
}
