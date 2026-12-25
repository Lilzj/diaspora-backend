using System.Globalization;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Places on an event follow what its organiser does (25 Dec 2026).
/// <para>
/// Only somebody who withdrew used to give the people waiting a place. An organiser who found a bigger hall and raised
/// the limit left them waiting beside empty chairs, and one who called off a date of a repeating event left everybody
/// "going" to it.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeWaitingListTests : PooledIdentityTestBase
{
    public CommunityLifeWaitingListTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A higher limit ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Two more places, for a queue of one, a family of three, one and one. The family does not fit and keeps its
    /// place in the queue, and the last one finds the hall full again.
    /// </summary>
    [Theory]
    [InlineData("limit")]
    [InlineData("event")]
    [InlineData("ThisOccurrence")]
    [InlineData("ThisAndFuture")]
    [InlineData("EntireSeries")]
    public async Task A_higher_limit_lets_in_as_many_as_fit_in_the_order_they_came(string route)
    {
        var world = await FullAsync(places: 2, 1, 3, 1, 1);

        await LimitAsync(world, route, 4);

        (await StatusesAsync(world)).Should().Equal(
            RsvpStatus.Going, RsvpStatus.Waitlisted, RsvpStatus.Going, RsvpStatus.Waitlisted);
        (await PlacesAsync(world.Date)).Should().Be((4, 4, 4));

        (await ToldAboutTheirPlaceAsync(world)).Should().Equal([1, 0, 1, 0], "each is told once, and nobody else is");
    }

    [Theory]
    [InlineData("limit")]
    [InlineData("ThisOccurrence")]
    [InlineData("ThisAndFuture")]
    [InlineData("EntireSeries")]
    public async Task No_limit_lets_everybody_in(string route)
    {
        var world = await FullAsync(places: 2, 1, 3, 1);

        await LimitAsync(world, route, null);

        (await StatusesAsync(world)).Should().OnlyContain(status => status == RsvpStatus.Going);
        (await PlacesAsync(world.Date)).Should().Be((null, 7, 0));
        (await ToldAboutTheirPlaceAsync(world)).Should().Equal(1, 1, 1);
    }

    /// <summary>Two dates with a queue each, and a new limit from the second on.</summary>
    [Fact]
    public async Task A_limit_for_this_and_future_leaves_the_queue_of_the_dates_before()
    {
        var world = await FullAsync(places: 1, 1);
        var before = world.Dates[0].Id;
        var after = world.Dates[2].Id;

        foreach (var date in new[] { before, after })
        {
            await world.Holder.AnswerAsync(date);
            await world.Waiting[0].AnswerAsync(date);
        }

        await LimitAsync(world, "ThisAndFuture", 2);

        (await PlacesAsync(before)).Should().Be((1, 1, 1));
        (await PlacesAsync(world.Date)).Should().Be((2, 2, 0));
        (await PlacesAsync(after)).Should().Be((2, 2, 0));
    }

    /// <summary>The queue is read a hundred at a time.</summary>
    [Fact]
    public async Task A_long_queue_is_let_in_to_the_last_free_place()
    {
        var world = await FullAsync(places: 1);
        var queue = await QueueAsync(world.Date, Enumerable.Repeat(1, 120));

        await LimitAsync(world, "limit", 111);

        (await WaitingOfAsync(world.Date)).Should().Equal(queue[110..]);
        (await PlacesAsync(world.Date)).Should().Be((111, 111, 10));
    }

    [Fact]
    public async Task Somebody_behind_a_hundred_families_gets_the_place_that_only_they_fit()
    {
        var world = await FullAsync(places: 1);
        var queue = await QueueAsync(world.Date, [.. Enumerable.Repeat(4, 105), 1]);

        await LimitAsync(world, "limit", 3);

        (await WaitingOfAsync(world.Date)).Should().Equal(queue[..105]);
    }

    // ── Somebody who withdraws ──────────────────────────────────────────────────────────────────

    /// <summary>One place was free already, and too little for the two who wait. With one more it is enough.</summary>
    [Fact]
    public async Task A_withdrawal_gives_away_the_places_that_were_free_already_too()
    {
        var world = await FullAsync(places: 5);
        var date = world.Dates[2].Id;
        var (leaving, couple) = (await SomebodyAsync(), await SomebodyAsync());
        await world.Holder.AnswerAsync(date, party: 3);
        await leaving.AnswerAsync(date);
        await couple.AnswerAsync(date, party: 2);
        (await PlacesAsync(date)).Should().Be((5, 4, 2));

        await leaving.WithdrawAsync(date);

        (await PlacesAsync(date)).Should().Be((5, 5, 0));
    }

    /// <summary>People whose event lost its limit before that let anybody in.</summary>
    [Fact]
    public async Task A_withdrawal_lets_everybody_in_where_there_is_no_limit()
    {
        var world = await FullAsync(places: null);
        await QueueAsync(world.Date, [2, 1]);

        await world.Holder.WithdrawAsync(world.Date);

        (await PlacesAsync(world.Date)).Should().Be((null, 3, 0));
    }

    // ── A date called off ───────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("series")]
    [InlineData("date")]
    [InlineData("event")]
    public async Task Calling_off_gives_every_place_back_and_nobody_waiting_gets_one(string what)
    {
        var world = await FullAsync(places: 2, 1);
        var other = world.Dates[2].Id;
        await world.Holder.AnswerAsync(other);

        await CallOffAsync(world, what);

        foreach (var person in new[] { world.Holder, world.Waiting[0] })
        {
            var answer = await Factory.AnswerOfAsync(world.Date, person.Id);
            answer!.Status.Should().Be(RsvpStatus.Cancelled);
            answer.DeclineReason.Should().Be(RsvpDeclineReason.EventCancelled, "it is no mark against them");
            (await Factory.ToldAsync(world.Date, person.Id)).Should().Equal("events.cancelled");
        }

        (await PlacesAsync(world.Date)).Should().Be((2, 0, 0));
        (await ToldAboutTheirPlaceAsync(world)).Should().Equal(0);

        (await PlacesAsync(other)).Going.Should().Be(what == "series" ? 0 : 1);
        (await Factory.AnswerOfAsync(other, world.Holder.Id))!.Status.Should().Be(
            what == "series" ? RsvpStatus.Cancelled : RsvpStatus.Going);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The second date of a weekly series, with every place taken by one person's party, and the people waiting for one
    /// in the order they came.
    /// </summary>
    private sealed record World(
        ListingPerson Organiser, Guid Series, List<SeriesDateRow> Dates, ListingPerson Holder, List<ListingPerson> Waiting)
    {
        public Guid Date => Dates[1].Id;
    }

    private async Task<ListingPerson> SomebodyAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    private async Task<World> FullAsync(int? places, params int[] parties)
    {
        var organiser = await SomebodyAsync();
        var first = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var series = await organiser.SeriesAsync(first, Weekly(1, null, first.DayOfWeek), capacity: places);
        var world = new World(organiser, series, await Factory.DatesAsync(series), await SomebodyAsync(), []);

        await world.Holder.AnswerAsync(world.Date, party: places ?? 1);

        foreach (var party in parties)
        {
            var person = await SomebodyAsync();
            await person.AnswerAsync(world.Date, party: party);
            world.Waiting.Add(person);
        }

        await Factory.DrainOutboxAsync();
        (await StatusesAsync(world)).Should().OnlyContain(status => status == RsvpStatus.Waitlisted);

        return world;
    }

    /// <summary>A queue longer than anybody would sign up one by one, in the order it is given.</summary>
    private Task<List<Guid>> QueueAsync(Guid date, IEnumerable<int> parties) =>
        Factory.ReadAsync(async db =>
        {
            var start = DateTimeOffset.UtcNow;
            var queue = parties.Select((party, place) => EventRsvp.Respond(
                EventRsvpId.New(), CommunityEventId.From(date), null, UserId.New(), RsvpStatus.Waitlisted, party,
                Guid.NewGuid(), start.AddSeconds(place)).Value).ToList();

            db.AddRange(queue);
            await db.SaveChangesAsync();

            // The audit writes one moment on all of them.
            foreach (var (answer, place) in queue.Select((answer, place) => (answer, place)))
            {
                answer.SetCreated(start.AddSeconds(place), userId: null);
            }

            await db.SaveChangesAsync();

            return queue.ConvertAll(answer => answer.Id.Value);
        });

    private static Task LimitAsync(World world, string route, int? limit) => route switch
    {
        "limit" => world.Organiser.SaveEventAsync(HttpMethod.Put, $"{world.Date}/capacity", new { capacity = limit }),
        "event" => world.Organiser.SaveEventAsync(HttpMethod.Patch, $"{world.Date}", new { capacity = limit }),
        _ => world.Organiser.SaveSeriesAsync(
            world.Series, new { scope = route, occurrenceId = world.Date, capacity = limit, clearCapacity = limit is null })
    };

    private static async Task CallOffAsync(World world, string what)
    {
        switch (what)
        {
            case "series":
                (await world.Organiser.Client.DeleteAsync($"{Series}/{world.Series}")).IsSuccessStatusCode.Should().BeTrue();
                break;
            case "date":
                await world.Organiser.SaveDateAsync(world.Date, new { status = "Cancelled", reason = "The hall is closed." });
                break;
            default:
                await world.Organiser.SaveEventAsync(HttpMethod.Post, $"{world.Date}/cancel", new { reason = "The hall is closed." });
                break;
        }
    }

    private async Task<List<RsvpStatus>> StatusesAsync(World world)
    {
        var statuses = new List<RsvpStatus>();

        foreach (var person in world.Waiting)
        {
            statuses.Add((await Factory.AnswerOfAsync(world.Date, person.Id))!.Status);
        }

        return statuses;
    }

    /// <summary>What the event says about itself: its limit, how many are going and how many are waiting.</summary>
    private Task<(int? Limit, int Going, int Waiting)> PlacesAsync(Guid date) => Factory.ReadAsync(async db =>
    {
        var row = await db.Set<CommunityEvent>().AsNoTracking().SingleAsync(item => item.Id == CommunityEventId.From(date));

        return (row.Capacity.Maximum, row.Capacity.GoingCount, row.Capacity.WaitlistCount);
    });

    private Task<List<Guid>> WaitingOfAsync(Guid date) => Factory.ReadAsync(async db =>
        (await db.Set<EventRsvp>().AsNoTracking()
            .Where(row => row.EventId == CommunityEventId.From(date) && row.Status == RsvpStatus.Waitlisted)
            .ToListAsync())
        .OrderBy(row => row.CreatedAt).Select(row => row.Id.Value).ToList());

    /// <summary>How often each of the people waiting heard about their place, beyond that they were waiting for one.</summary>
    private async Task<List<int>> ToldAboutTheirPlaceAsync(World world)
    {
        await Factory.DrainOutboxAsync();
        var subject = world.Date.ToString("D", CultureInfo.InvariantCulture);
        var told = new List<int>();

        foreach (var person in world.Waiting)
        {
            told.Add(await Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters().AsNoTracking().CountAsync(
                message => message.RecipientUserId == UserId.From(person.Id)
                           && message.Source.SubjectId == subject
                           && message.TemplateKey == NotificationTemplateKeys.EventRsvpConfirmed)) - 1);
        }

        return told;
    }
}
