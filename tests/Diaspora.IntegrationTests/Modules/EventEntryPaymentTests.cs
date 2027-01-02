using System.Net;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife;
using Diaspora.Modules.Financial;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>What an event costs, and paying the organizer for it from the wallet, over HTTP (1 Jan 2027).</summary>
[Collection(PlacementCollection.Name)]
public sealed class EventEntryPaymentTests : DirectPaymentTestBase
{
    private const string Event = "Event";

    private const decimal Entry = 500m;

    public EventEntryPaymentTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── What it costs ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_event_says_what_it_costs_on_its_page_and_on_its_card()
    {
        var (organiser, supper) = await SupperAsync();

        foreach (var read in new[] { await organiser.GetAsync($"{Events}/{supper}"), await CardAsync(organiser, supper) })
        {
            read.GetProperty("isFree").GetBoolean().Should().BeFalse();
            read.GetProperty("entryPrice").GetDecimal().Should().Be(Entry);
            read.GetProperty("entryCurrency").GetString().Should().Be("MUR");
        }
    }

    [Theory]
    [InlineData(true, 500, "MUR", CommunityLifeErrorCodes.EntryPriceOnFreeEvent)]
    [InlineData(false, -1, "MUR", CommunityLifeErrorCodes.EntryPriceInvalid)]
    [InlineData(false, 1_000_000_000, "MUR", CommunityLifeErrorCodes.EntryPriceInvalid)]
    [InlineData(false, 500, null, CommunityLifeErrorCodes.EntryCurrencyInvalid)]
    [InlineData(false, 500, "rupees", CommunityLifeErrorCodes.EntryCurrencyInvalid)]
    public async Task A_price_that_says_nothing_is_refused(bool isFree, int price, string? currency, string code)
    {
        var organiser = await BuyerAsync();

        await ShouldBeRefusedAsync(
            await organiser.PostAsync(Events, New(isFree, price, currency)), HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public async Task The_price_can_be_changed_taken_away_and_put_back()
    {
        var (organiser, supper) = await SupperAsync();

        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { entryPrice = 650m });
        (await PriceAsync(organiser, supper)).Should().Be((false, 650m, "MUR"));

        // Nought: it still costs something, and that is paid at the door.
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { entryPrice = 0m });
        (await PriceAsync(organiser, supper)).Should().Be((false, null, null));

        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { entryPrice = 20m, entryCurrency = "gbp" });
        (await PriceAsync(organiser, supper)).Should().Be((false, 20m, "GBP"));

        // Another detail leaves it alone.
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { dressCode = "White" });
        (await PriceAsync(organiser, supper)).Should().Be((false, 20m, "GBP"));

        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { isFree = true });
        (await PriceAsync(organiser, supper)).Should().Be((true, null, null));
    }

    [Fact]
    public async Task A_copy_costs_what_the_event_did()
    {
        var (organiser, supper) = await SupperAsync();
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { dressCode = "White", isFamilyFriendly = true });

        var copy = (await DataAsync(await organiser.PostAsync($"{Events}/{supper}/duplicate", new { })))
            .GetProperty("eventId").GetGuid();

        (await PriceAsync(organiser, copy)).Should().Be((false, Entry, "MUR"));
        var read = await organiser.GetAsync($"{Events}/{copy}");
        read.GetProperty("dressCode").GetString().Should().Be("White");
        read.GetProperty("isFamilyFriendly").GetBoolean().Should().BeTrue();

        // And each has a price of its own.
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{copy}", new { entryPrice = 800m });
        (await PriceAsync(organiser, supper)).Should().Be((false, Entry, "MUR"));
    }

    [Fact]
    public async Task Every_date_of_a_series_costs_what_the_series_says()
    {
        var organiser = await BuyerAsync();
        var first = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));

        var series = await DataAsync(await organiser.PostAsync(Series, new
        {
            title = $"Dance class {Guid.NewGuid():N}",
            summary = "Every week, for everybody.",
            categoryKey = "community-meeting",
            startDate = first.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            startTime = "19:00:00",
            durationMinutes = 120,
            timeZoneId = London,
            recurrence = Weekly(1, 3, first.DayOfWeek),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            isFree = false,
            entryPrice = Entry,
            entryCurrency = "MUR",
            publish = true
        }));
        series.GetProperty("entryPrice").GetDecimal().Should().Be(Entry);
        series.GetProperty("entryCurrency").GetString().Should().Be("MUR");

        var dates = await Factory.DatesAsync(series.GetProperty("seriesId").GetGuid());
        dates.Should().HaveCount(3);

        foreach (var date in dates)
        {
            (await PriceAsync(organiser, date.Id)).Should().Be((false, Entry, "MUR"));
        }

        // One date is paid for, and not the other ones.
        var guest = await WithMoneyAsync(Entry * 2);
        await guest.AnswerAsync(dates[0].Id);
        await guest.AnswerAsync(dates[1].Id);
        await PaidForAsync(guest, Event, dates[0].Id, Entry);
        (await QuoteAsync(guest, dates[1].Id)).GetProperty("canPay").GetBoolean().Should().BeTrue();
    }

    // ── Paying it ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Whoever_is_going_pays_the_organiser_once()
    {
        var (organiser, supper) = await SupperAsync();
        var guest = await WithMoneyAsync(Entry * 3);
        await guest.AnswerAsync(supper);

        await PaidForAsync(guest, Event, supper, Entry);

        (await BalanceAsync(guest)).Should().Be(Entry * 2);
        (await BalanceAsync(organiser)).Should().Be(Entry);
        (await HeardAsync(organiser)).Should().ContainSingle();
        await ShouldBeRefusedAsync(
            await PayForAsync(guest, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentAlreadyPaid);
        (await BalanceAsync(organiser)).Should().Be(Entry);
    }

    [Fact]
    public async Task A_place_comes_first()
    {
        var (organiser, supper) = await SupperAsync(capacity: 1);
        var (first, second) = (await WithMoneyAsync(Entry), await WithMoneyAsync(Entry));

        await NoPlaceYetAsync(first, supper);

        // Interested is not going, and nor is waiting for a place.
        await first.AnswerAsync(supper, "Interested");
        await NoPlaceYetAsync(first, supper);
        await first.AnswerAsync(supper);
        await second.AnswerAsync(supper);
        await NoPlaceYetAsync(second, supper);

        await PaidForAsync(first, Event, supper, Entry);

        // Who cannot come any more gives up the place, and the one who waited pays for it.
        await first.WithdrawAsync(supper);
        await Factory.DrainOutboxAsync();
        await PaidForAsync(second, Event, supper, Entry);
        (await BalanceAsync(organiser)).Should().Be(Entry * 2, "the first payment goes back when the organiser says so");
    }

    [Fact]
    public async Task Somebody_who_brings_others_pays_for_all_of_them()
    {
        var (organiser, supper) = await SupperAsync();
        var guest = await WithMoneyAsync(Entry * 3);
        await guest.AnswerAsync(supper, party: 3);

        var quote = await QuoteAsync(guest, supper);
        Rupees(quote.GetProperty("price")).Should().Be(Entry * 3);
        quote.GetProperty("description").GetString().Should().EndWith(" for 3");

        await ShouldBeRefusedAsync(
            await PayForAsync(guest, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentPriceChanged);
        await PaidForAsync(guest, Event, supper, Entry * 3);
        (await BalanceAsync(organiser)).Should().Be(Entry * 3);
    }

    [Fact]
    public async Task An_event_that_takes_no_answers_is_paid_for_without_one()
    {
        var (_, fair) = await SupperAsync(requiresRsvp: false);
        var guest = await WithMoneyAsync(Entry);

        await PaidForAsync(guest, Event, fair, Entry);
    }

    [Fact]
    public async Task What_is_free_or_paid_at_the_door_or_called_off_is_not_paid_for_here()
    {
        var guest = await WithMoneyAsync(Entry);
        var (organiser, free) = await SupperAsync(price: null, isFree: true);
        var (_, atTheDoor) = await SupperAsync(price: null);

        foreach (var supper in new[] { free, atTheDoor })
        {
            await guest.AnswerAsync(supper);
            await ShouldBeRefusedAsync(
                await PayForAsync(guest, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentNoPrice);
        }

        var (host, off) = await SupperAsync();
        await guest.AnswerAsync(off);
        await DataAsync(await host.PostAsync($"{Events}/{off}/cancel", new { reason = "The hall has flooded." }));
        await ShouldBeRefusedAsync(
            await PayForAsync(guest, Event, off, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentSubjectOver);

        (await BalanceAsync(guest)).Should().Be(Entry);
        (await BalanceAsync(organiser)).Should().Be(0m);
    }

    /// <summary>It is over once its time is, whether or not the organiser says so.</summary>
    [Fact]
    public async Task Nobody_pays_for_an_event_whose_time_is_over()
    {
        var guest = await WithMoneyAsync(Entry);
        var host = await BuyerAsync();
        var supper = await AgoAsync(TimeSpan.FromDays(2), async () =>
        {
            var (_, yesterdays) = await SupperAsync(organiser: host, startsAt: DateTimeOffset.UtcNow.AddDays(-1));
            await guest.AnswerAsync(yesterdays);

            return yesterdays;
        });

        (await QuoteAsync(guest, supper)).GetProperty("refusalCode").GetString()
            .Should().Be(FinancialErrorCodes.DirectPaymentSubjectOver);
        await ShouldBeRefusedAsync(
            await PayForAsync(guest, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentSubjectOver);
        (await BalanceAsync(guest)).Should().Be(Entry);
    }

    [Fact]
    public async Task The_organiser_has_nobody_to_pay_and_a_draft_is_nobody_elses()
    {
        var (organiser, supper) = await SupperAsync();
        await ShouldBeRefusedAsync(
            await PayForAsync(organiser, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentOwnSubject);

        var draft = (await DataAsync(await organiser.PostAsync(Events, New(isFree: false, Entry, "MUR"))))
            .GetProperty("eventId").GetGuid();
        var guest = await WithMoneyAsync(Entry);
        (await PayForAsync(guest, Event, draft, Entry)).IsSuccessStatusCode.Should().BeFalse();
        (await BalanceAsync(guest)).Should().Be(Entry);
    }

    /// <summary>Whoever cannot open an event is not told its name or its price by what there is to pay.</summary>
    [Fact]
    public async Task A_private_event_is_not_there_for_whoever_cannot_open_it()
    {
        var (organiser, supper) = await SupperAsync();
        await organiser.SaveEventAsync(HttpMethod.Patch, $"{supper}", new { visibility = "Private" });
        var stranger = await WithMoneyAsync(Entry);

        await ShouldBeRefusedAsync(
            await stranger.Client.GetAsync($"{Direct}/quote?subjectType={Event}&subjectId={supper}"),
            HttpStatusCode.NotFound,
            FinancialErrorCodes.DirectPaymentSubjectNotFound);
        await ShouldBeRefusedAsync(
            await PayForAsync(stranger, Event, supper, Entry), HttpStatusCode.NotFound, FinancialErrorCodes.DirectPaymentSubjectNotFound);
        (await BalanceAsync(stranger)).Should().Be(Entry);
    }

    /// <summary>Every event is paid for from the wallet, with the price on its page.</summary>
    [Fact]
    public async Task An_event_is_paid_for_in_this_one_way()
    {
        var (_, supper) = await SupperAsync();
        var guest = await WithMoneyAsync(Entry);
        await guest.AnswerAsync(supper);

        await ShouldBeRefusedAsync(
            await guest.PostAsync(
                $"{Financial}/payment-intents",
                new { amount = Entry, currency = "MUR", methodKind = "Wallet", description = "Entry", subjectType = Event, subjectId = supper }),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentRequired);
    }

    [Fact]
    public async Task The_organiser_gives_the_entry_back_and_it_can_be_paid_again()
    {
        var (organiser, supper) = await SupperAsync();
        var guest = await WithMoneyAsync(Entry);
        await guest.AnswerAsync(supper);
        var payment = await PaidForAsync(guest, Event, supper, Entry);

        await DataAsync(await GiveBackAsync(organiser, payment));

        (await BalanceAsync(guest)).Should().Be(Entry);
        (await BalanceAsync(organiser)).Should().Be(0m);
        await PaidForAsync(guest, Event, supper, Entry);
    }

    // ── What the tests are made of ──────────────────────────────────────────────────────────────

    private static object New(
        bool isFree,
        decimal? price,
        string? currency,
        int? capacity = null,
        bool requiresRsvp = true,
        DateTimeOffset? startsAt = null)
    {
        var starts = startsAt ?? DateTimeOffset.UtcNow.AddDays(14);

        return new
        {
            title = $"Supper {Guid.NewGuid():N}",
            summary = "An evening for everybody.",
            categoryKey = "community-meeting",
            startsAt = starts,
            endsAt = starts.AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            requiresRsvp,
            capacity,
            isFree,
            entryPrice = price,
            entryCurrency = currency
        };
    }

    private async Task<(ListingPerson Organiser, Guid Supper)> SupperAsync(
        decimal? price = Entry,
        bool isFree = false,
        int? capacity = null,
        bool requiresRsvp = true,
        ListingPerson? organiser = null,
        DateTimeOffset? startsAt = null)
    {
        organiser ??= await BuyerAsync();
        var supper = (await DataAsync(await organiser.PostAsync(
            Events, New(isFree, price, price is null ? null : "MUR", capacity, requiresRsvp, startsAt)))).GetProperty("eventId").GetGuid();
        await DataAsync(await organiser.PostAsync($"{Events}/{supper}/publish", new { }));

        return (organiser, supper);
    }

    private async Task NoPlaceYetAsync(ListingPerson guest, Guid supper)
    {
        (await QuoteAsync(guest, supper)).GetProperty("refusalCode").GetString()
            .Should().Be(FinancialErrorCodes.DirectPaymentPlaceFirst);
        await ShouldBeRefusedAsync(
            await PayForAsync(guest, Event, supper, Entry), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentPlaceFirst);
        (await BalanceAsync(guest)).Should().Be(Entry);
    }

    private static Task<JsonElement> QuoteAsync(ListingPerson guest, Guid supper) =>
        guest.GetAsync($"{Direct}/quote?subjectType={Event}&subjectId={supper}");

    private static async Task<(bool IsFree, decimal? Price, string? Currency)> PriceAsync(ListingPerson reader, Guid supper)
    {
        var read = await reader.GetAsync($"{Events}/{supper}");

        return (
            read.GetProperty("isFree").GetBoolean(),
            read.TryGetProperty("entryPrice", out var price) && price.ValueKind == JsonValueKind.Number ? price.GetDecimal() : null,
            read.TryGetProperty("entryCurrency", out var currency) ? currency.GetString() : null);
    }

    private static async Task<JsonElement> CardAsync(ListingPerson organiser, Guid supper) =>
        (await organiser.GetAsync($"{Events}/mine?limit=50")).GetProperty("items").EnumerateArray()
            .Single(card => card.GetProperty("eventId").GetGuid() == supper);
}
