using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Analytics.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Whoever posts what they are looking for is found by whoever has one (24 Dec 2026).
/// <para>
/// Nobody found them. A buying request has no stock to count, and every list asked for a unit that was still free. When
/// its owner had found one and said so, it was not closed either: people went on being shown it, and it counted as
/// something its owner had sold.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class BuyingRequestTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/marketplace";
    private const string Request = "Wanted";
    private const string ForSale = "FixedPrice";

    // Andorra, where no other test has anything: the newest there, and the numbers, are these.
    private const string Country = "AD";
    private const double Latitude = 42.5063;
    private const double Longitude = 1.5218;

    private static readonly string Here = FormattableString.Invariant(
        $"latitude={Latitude}&longitude={Longitude}&radiusKm=2");

    public BuyingRequestTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Finding one ─────────────────────────────────────────────────────────────────────────

    /// <summary>Beside something for sale in the same place, so that a list this asks wrongly shows as well.</summary>
    [Fact]
    public async Task A_buying_request_is_found_wherever_something_for_sale_is()
    {
        var visitor = await PersonAsync();
        var item = await PublishedAsync(ForSale, isPinned: true);
        var request = await PublishedAsync(Request, isPinned: true);

        (await MissingFromAsync(visitor, item)).Should().BeEmpty("these lists show what is for sale");
        (await MissingFromAsync(visitor, request)).Should().BeEmpty();

        var onTheMap = await visitor.GetAsync(
            "/api/v1/location/map/clusters?bounds=42.55,42.46,1.57,1.47&resourceTypes=marketplace");
        var aroundIt = await visitor.GetAsync($"/api/v1/geo/area?{Here}&countryCode={Country}");

        onTheMap.GetProperty("clusters").EnumerateArray()
            .Sum(cluster => cluster.GetProperty("counts").GetProperty("marketplace").GetInt32()).Should().Be(2);
        aroundIt.GetProperty("resourceCounts").GetProperty("marketplace").GetInt32().Should().Be(2);
    }

    /// <summary>What is counted needs one left. What is not counted is there until its owner closes it.</summary>
    [Theory]
    [InlineData(2, true, 1, true)]
    [InlineData(2, true, 2, false)]
    [InlineData(2, false, 2, true)]
    [InlineData(0, false, 1, true)]
    public async Task An_item_is_found_and_can_be_reserved_while_there_is_one(
        int stock, bool isCounted, int sold, bool isThere)
    {
        var visitor = await PersonAsync();
        var item = await PublishedAsync(ForSale);

        await DataAsync(await item.Owner.Client.PutAsJsonAsync(
            $"{item.Page}/stock", new { quantity = stock, isTracked = isCounted }));
        await SendAsync(item.Owner, $"{item.Page}/sold", new { quantity = sold });

        (await IsFoundAsync(visitor, item)).Should().Be(isThere);
        (await visitor.PostAsync($"{item.Page}/reservations", new { quantity = 1 }))
            .IsSuccessStatusCode.Should().Be(isThere);
    }

    // ── What people can do about one ────────────────────────────────────────────────────────

    /// <summary>Its amount is what somebody would pay, so nobody pays it, bids on it or has it put aside.</summary>
    [Fact]
    public async Task A_buying_request_takes_messages_and_nothing_else()
    {
        var visitor = await PersonAsync();
        var request = await PublishedAsync(Request);

        var page = await visitor.GetAsync(request.Page);
        page.GetProperty("isAvailable").GetBoolean().Should().BeTrue("its owner is still looking");
        page.GetProperty("acceptsReservations").GetBoolean().Should().BeFalse();
        page.GetProperty("acceptsOffers").GetBoolean().Should().BeFalse();

        (await RefusalAsync(visitor, $"{request.Page}/reservations", new { quantity = 1 }))
            .Should().Match<Refusal>(answer =>
                answer.Status == HttpStatusCode.Conflict && answer.Code == "marketplace.reservation.not-accepted-here");
        (await RefusalAsync(visitor, $"{request.Page}/offers", new { amount = 40m, currency = "EUR", quantity = 1 }))
            .Should().Match<Refusal>(answer =>
                answer.Status == HttpStatusCode.Conflict && answer.Code == "marketplace.offer.not-accepted-here");

        await visitor.AskAboutItemAsync(request.Id, "I have one. Would you like to see it?");
        (await ConversationAsync(request.Owner, request)).Should().NotBe("Closed");
    }

    // ── When its owner has found one ────────────────────────────────────────────────────────

    [Fact]
    public async Task A_buying_request_is_closed_for_good_when_its_owner_has_found_one()
    {
        var visitor = await PersonAsync();
        var request = await PublishedAsync(Request);
        await visitor.AskAboutItemAsync(request.Id, "I have one. Would you like to see it?");
        (await IsFoundAsync(visitor, request)).Should().BeTrue();
        (await IsSuggestedAsync(visitor, request)).Should().BeTrue();

        await SendAsync(request.Owner, $"{request.Page}/sold", new { });

        (await IsFoundAsync(visitor, request)).Should().BeFalse();
        (await IsSuggestedAsync(visitor, request)).Should().BeFalse();
        (await ConversationAsync(visitor, request)).Should().Be("Closed");

        // The way back for what was only taken off.
        await SendAsync(request.Owner, $"{request.Page}/archive", new { });
        await SendAsync(request.Owner, $"{request.Page}/restore", new { });

        var answer = await RefusalAsync(request.Owner, $"{request.Page}/publish", new { });
        answer.Status.Should().Be(HttpStatusCode.Conflict);
        answer.Code.Should().Be("marketplace.listing.sold");
        answer.Words.Should().Be(
            "This request is closed, because you found what you were looking for. To look for something else, post a new "
            + "request.");
        (await IsFoundAsync(visitor, request)).Should().BeFalse();

        // One that was closed before this was put right is stored as something that nobody counts.
        var id = MarketplaceListingId.From(request.Id);
        await Factory.ReadAsync(db => db.Set<MarketplaceListing>().Where(listing => listing.Id == id)
            .ExecuteUpdateAsync(row => row
                .SetProperty(listing => listing.Inventory.Quantity, 0)
                .SetProperty(listing => listing.Inventory.IsTracked, false)));
        (await RefusalAsync(request.Owner, $"{request.Page}/publish", new { })).Should().Be(answer);
    }

    /// <summary>
    /// Whoever posted a request has sold nothing, whoever had one for them has bought nothing, and somebody who waits
    /// for an item like it has not missed one. The first row is what the same request does about something for sale.
    /// </summary>
    [Theory]
    [InlineData(ForSale, 1)]
    [InlineData(Request, 0)]
    public async Task Finding_what_one_was_looking_for_is_not_a_sale(string type, int sales)
    {
        var listing = await PublishedAsync(type);
        await Factory.DrainOutboxAsync();

        var watcher = await WatcherAsync("availabilityChange");
        var other = await PersonAsync();

        await SendAsync(listing.Owner, $"{listing.Page}/sold", new { buyerUserId = other.Id });
        await Factory.DrainOutboxAsync();

        (await watcher.GetAsync($"{Root}/sellers/{listing.SellerId}"))
            .GetProperty("statistics").GetProperty("completedSales").GetInt32().Should().Be(sales);
        (await listing.Owner.GetAsync($"{listing.Page}/analytics"))
            .GetProperty("sales").GetInt64().Should().Be(sales);
        (await Factory.ReadAsync(db => db.Set<AnalyticsEvent>().AsNoTracking()
                .CountAsync(entry => entry.ContentId == listing.Id && entry.Qualifier == "sale")))
            .Should().Be(sales);
        var whoHadIt = UserId.From(other.Id);
        (await Factory.ReadAsync(db => db.Set<UserSignal>().AsNoTracking()
                .CountAsync(signal => signal.UserId == whoHadIt && signal.Kind == SignalKind.Transacted)))
            .Should().Be(sales, "only somebody who bought one is shown more like it");
        (await Factory.NoticesAsync(watcher.Id)).Count(notice => notice.Title.StartsWith("No longer available", StringComparison.Ordinal))
            .Should().Be(sales);
    }

    /// <summary>Its amount is a budget, so somebody who waits for a lower price has nothing to hear.</summary>
    [Theory]
    [InlineData(ForSale, 1)]
    [InlineData(Request, 0)]
    public async Task A_smaller_budget_is_not_a_lower_price(string type, int times)
    {
        var listing = await PublishedAsync(type);
        await Factory.DrainOutboxAsync();

        var watcher = await WatcherAsync("priceChange");
        var automation = (await SendAsync(watcher, "/api/v1/automations", new
        {
            name = "Lower prices",
            trigger = new { key = "savedSearch.priceChanged" },
            conditions = Array.Empty<object>(),
            actions = new[] { new { key = "notify.self" } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        })).GetProperty("id").GetString();

        await DataAsync(await listing.Owner.Client.PutAsJsonAsync(listing.Page, new
        {
            title = listing.Title,
            description = "For a child of about four.",
            condition = "Good",
            price = 45m,
            currency = "EUR",
            countryCode = Country,
            offersPickup = true
        }));
        await Factory.DrainOutboxAsync();

        (await watcher.GetAsync($"/api/v1/automations/runs?automationId={automation}"))
            .GetProperty("items").GetArrayLength().Should().Be(times);
    }

    // ── Setting up ──────────────────────────────────────────────────────────────────────────

    private sealed record Thing(Guid Id, string Type, string Title, ListingPerson Owner, Guid SellerId)
    {
        public string Page => $"{Root}/listings/{Id}";
    }

    private sealed record Refusal(HttpStatusCode Status, string Code, string Words);

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>Somebody who has asked to be told when something like it changes.</summary>
    private async Task<ListingPerson> WatcherAsync(string change)
    {
        var watcher = await PersonAsync();
        await SendAsync(watcher, "/api/v1/automations/saved-searches", new
        {
            subject = "marketplace",
            name = "Andorra",
            criteria = JsonSerializer.Serialize(new { country = Country }),
            alertsEnabled = true,
            alertFrequency = "instant",
            watchFor = new[] { change }
        });

        return watcher;
    }

    /// <summary>As the app sends it. A request has no photo, no stock and an amount that is a budget.</summary>
    private async Task<Thing> PublishedAsync(string type, bool isPinned = false)
    {
        var owner = await PersonAsync();
        var seller = await owner.SellerAsync("The Integration Suite");
        var title = $"Test {Guid.NewGuid():N}";

        var id = (await SendAsync(owner, $"{Root}/listings", new
        {
            title,
            description = "For a child of about four.",
            categoryKey = "bicycles",
            listingType = type,
            condition = "Good",
            price = 60m,
            currency = "EUR",
            countryCode = Country,
            cityName = "Andorra la Vella",
            latitude = isPinned ? Latitude : (double?)null,
            longitude = isPinned ? Longitude : (double?)null,
            offersPickup = true,
            mediaIds = type == Request ? [] : new[] { Guid.NewGuid() }
        })).GetProperty("listingId").GetGuid();

        var listing = new Thing(id, type, title, owner, seller);
        await SendAsync(owner, $"{listing.Page}/publish", new { });

        return listing;
    }

    // ── What people see ─────────────────────────────────────────────────────────────────────

    /// <summary>Which of the lists that somebody would look through for it do not have it.</summary>
    private static async Task<string> MissingFromAsync(ListingPerson visitor, Thing listing)
    {
        var lists = new Dictionary<string, Func<Task<JsonElement>>>
        {
            ["a search for its words"] = () => SearchAsync(visitor, new { text = listing.Title }),
            ["the filter for what it is"] = () => SearchAsync(
                visitor, new { countryCode = Country, listingTypes = new[] { listing.Type } }),
            ["a search around its place"] = () => SearchAsync(
                visitor, new { latitude = Latitude, longitude = Longitude, radiusKm = 2 }),
            ["all that its owner has posted"] = () => SearchAsync(visitor, new { sellerId = listing.SellerId }),
            ["what is new, on the front page"] = async () =>
                (await visitor.GetAsync($"{Root}?country={Country}")).GetProperty("recentlyAdded"),
            ["what is near, on the front page"] = async () =>
                (await visitor.GetAsync($"{Root}?{Here}&country={Country}")).GetProperty("nearby"),
            ["the map"] = () => visitor.GetAsync($"/api/v1/location/nearby?{Here}&resourceTypes=marketplace")
        };

        var missing = new List<string>();

        foreach (var (name, read) in lists)
        {
            if (!Shows(await read(), listing))
            {
                missing.Add(name);
            }
        }

        return string.Join(", ", missing);
    }

    private static async Task<bool> IsFoundAsync(ListingPerson visitor, Thing listing) =>
        Shows(await SearchAsync(visitor, new { text = listing.Title }), listing);

    private async Task<bool> IsSuggestedAsync(ListingPerson visitor, Thing listing)
    {
        await Factory.DrainOutboxAsync();

        return Shows(
            await visitor.GetAsync($"/api/v1/recommendations/marketplace?country={Country}&limit=100&refresh=true"),
            listing);
    }

    /// <summary>How their conversation about it stands, as either of the two reads it.</summary>
    private static async Task<string?> ConversationAsync(ListingPerson person, Thing listing) =>
        (await person.GetAsync($"{Root}/conversations")).GetProperty("items").EnumerateArray()
            .Single(conversation => conversation.GetProperty("listingId").GetGuid() == listing.Id)
            .GetProperty("status").GetString();

    private static Task<JsonElement> SearchAsync(ListingPerson visitor, object search) =>
        SendAsync(visitor, $"{Root}/search", search);

    /// <summary>Its id is in no other listing's entry, whatever each list calls the field.</summary>
    private static bool Shows(JsonElement list, Thing listing) =>
        list.GetRawText().Contains(listing.Id.ToString(), StringComparison.OrdinalIgnoreCase);

    private static async Task<JsonElement> SendAsync(ListingPerson person, string path, object body) =>
        await DataAsync(await person.PostAsync(path, body));

    /// <summary>Asks for something that should be refused, and answers with what they are told.</summary>
    private static async Task<Refusal> RefusalAsync(ListingPerson person, string path, object body)
    {
        using var response = await person.PostAsync(path, body);
        var answer = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeFalse(answer);

        using var problem = JsonDocument.Parse(answer);

        return new Refusal(
            response.StatusCode,
            problem.RootElement.GetProperty("code").GetString()!,
            problem.RootElement.GetProperty("detail").GetString()!);
    }
}
