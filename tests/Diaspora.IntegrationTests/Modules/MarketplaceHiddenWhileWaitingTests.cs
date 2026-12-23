using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A seller who asks for their account to be deleted is told it is hidden straight away. Their shop and what they
/// sell go with the account thirty days later, so nobody finds them from the moment they ask (23 Dec 2026).
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class MarketplaceHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/marketplace";

    private static readonly TestStreet Street = new(-4.6191, 55.4513);

    public MarketplaceHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_a_seller_put_up_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var seller = await MemberAsync();
        var buyer = await MemberAsync();
        var guest = Factory.CreateClient();

        var sold = await ItemAsync(seller, "A chest of drawers", Street, category: "furniture");
        await ReviewAsync(buyer, seller, sold);

        var bicycles = await InCategoryAsync(guest);
        var inTheCountry = await InTheCountryAsync(buyer.Client);

        var words = Words("tandem");
        var (shop, item) = await ItemAsync(seller, words, Street);
        await PostAsync(buyer, $"{Root}/listings/{item}/save", new { note = "for the summer" });

        var shopAddress = await SlugAsync(guest, $"{Root}/sellers/{shop}");
        var itemAddress = await SlugAsync(guest, $"{Root}/listings/{item}");

        await HiddenWhileWaitingAsync(seller, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Finds(guest, $"{Root}/search", new { text = words }, item),
            ["the search in one shop"] = Finds(guest, $"{Root}/search", new { sellerId = shop }, item),
            ["the search around a point"] = Finds(
                guest,
                $"{Root}/search",
                new { latitude = Street.Latitude, longitude = Street.Longitude, radiusKm = 2 },
                item),
            ["the search as a member"] = Finds(buyer.Client, $"{Root}/search", new { text = words }, item),
            ["the front page"] = Lists(guest, $"{Root}?{Street.Near}", item),
            ["the map"] = Lists(buyer.Client, $"/api/v1/location/nearby?{Street.Near}&resourceTypes=marketplace", item),
            ["the number in its category"] = Above(bicycles, () => InCategoryAsync(guest)),
            ["the number in the country"] = Above(inTheCountry, () => InTheCountryAsync(buyer.Client)),
            ["somebody's saved list"] = Lists(buyer.Client, $"{Root}/saved", item),
            ["the listing"] = Opens(guest, $"{Root}/listings/{item}"),
            ["the listing by its address"] = Opens(guest, $"{Root}/listings/by-slug/{itemAddress}"),
            ["the shop"] = Opens(guest, $"{Root}/sellers/{shop}"),
            ["the shop by its address"] = Opens(guest, $"{Root}/sellers/by-slug/{shopAddress}"),
            ["what buyers wrote about the shop"] = Opens(guest, $"{Root}/sellers/{shop}/reviews")
        });
    }

    /// <summary>What they agreed is the buyer's record too, and a sale may still be handed over.</summary>
    [Fact]
    public async Task Somebody_who_made_an_offer_or_reserved_it_still_opens_the_listing()
    {
        var seller = await MemberAsync();
        var offering = await MemberAsync();
        var reserving = await MemberAsync();
        var passing = await MemberAsync();

        var (_, item) = await ItemAsync(seller, "Cargo bicycle", Street, quantity: 3);

        var offer = (await PostAsync(offering, $"{Root}/listings/{item}/offers", new
        {
            amount = 70m,
            currency = "USD",
            quantity = 1,
            message = "Would you take this?"
        })).GetProperty("offerId").GetGuid();
        var reservation = await ReserveAsync(reserving, item);

        await AskToBeDeletedAsync(seller);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the listing, for who made an offer"] = Opens(offering.Client, $"{Root}/listings/{item}"),
            ["the listing, for who reserved it"] = Opens(reserving.Client, $"{Root}/listings/{item}"),
            ["the offer"] = Opens(offering.Client, $"{Root}/offers/{offer}"),
            ["their list of offers"] = Lists(offering.Client, $"{Root}/offers?side=Buying", offer),
            ["the reservation"] = Opens(reserving.Client, $"{Root}/reservations/{reservation}"),
            ["their list of reservations"] =
                Lists(reserving.Client, $"{Root}/reservations?side=Buying", reservation)
        }, 1)).Should().BeEmpty("it is on their own record");

        (await Opens(passing.Client, $"{Root}/listings/{item}")()).Should().Be(0);

        // Reading it is all that is left: nothing new is begun with somebody who will not answer.
        (await offering.Client.PostAsJsonAsync($"{Root}/listings/{item}/conversation", new { message = "Hello?" }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await reserving.Client.PostAsJsonAsync($"{Root}/listings/{item}/reservations", new { quantity = 1 }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Staff_still_open_the_listing_and_the_shop()
    {
        var seller = await MemberAsync();
        var staff = await StaffAsync();

        var (shop, item) = await ItemAsync(seller, "Folding bicycle", Street);

        await AskToBeDeletedAsync(seller);

        (await Opens(staff.Client, $"{Root}/listings/{item}")()).Should().Be(1);
        (await Opens(staff.Client, $"{Root}/sellers/{shop}")()).Should().Be(1);
    }

    /// <summary>A link that says more than "not found" would tell a stranger that somebody is leaving.</summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var seller = await MemberAsync();
        var buyer = await MemberAsync();
        var guest = Factory.CreateClient();

        var (shop, item) = await ItemAsync(seller, "Unicycle", Street);

        await AskToBeDeletedAsync(seller);

        foreach (var (path, id) in ((string, Guid)[])
        [
            ("listings/{0}", item), ("sellers/{0}", shop), ("sellers/{0}/reviews", shop)
        ])
        {
            await AnswersAsForNothingAsync(guest, $"{Root}/{path}", id);
        }

        foreach (var (what, body) in ((string, object)[])
        [
            ("conversation", new { message = "Is it still there?" }),
            ("offers", new { amount = 70m, currency = "USD", quantity = 1, message = "Would you take this?" }),
            ("reservations", new { quantity = 1 })
        ])
        {
            await RefusesAsForNothingAsync(
                buyer.Client, HttpMethod.Post, $"{Root}/listings/{{0}}/{what}", item, body);
        }

        await RefusesAsForNothingAsync(
            buyer.Client,
            HttpMethod.Post,
            Root + "/sellers/{0}/reviews",
            shop,
            new { reservationId = Guid.NewGuid(), rating = 4 });
    }

    // ── Making things ────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> ReserveAsync(WaitingTestMember buyer, Guid item) =>
        (await PostAsync(buyer, $"{Root}/listings/{item}/reservations", new
        {
            quantity = 1,
            collectUntil = DateTimeOffset.UtcNow.AddDays(3),
            collectionPlace = "The clock tower"
        })).GetProperty("reservationId").GetGuid();

    private static async Task ReviewAsync(
        WaitingTestMember buyer, WaitingTestMember seller, (Guid Shop, Guid Item) sold)
    {
        var purchase = await ReserveAsync(buyer, sold.Item);

        await PostAsync(seller, $"{Root}/reservations/{purchase}", new { action = "Acknowledge" });
        await PostAsync(buyer, $"{Root}/reservations/{purchase}", new { action = "Complete" });
        await PostAsync(buyer, $"{Root}/sellers/{sold.Shop}/reviews", new
        {
            reservationId = purchase,
            rating = 5,
            body = "Exactly as described, and handed over on time."
        });
    }

    // ── Counting ─────────────────────────────────────────────────────────────────────────────

    private static async Task<int> InCategoryAsync(HttpClient reader) =>
        (await GetAsync(reader, $"{Root}/categories")).EnumerateArray()
            .Single(category => category.GetProperty("key").GetString() == "bicycles")
            .GetProperty("listingCount").GetInt32();

    private static Task<int> InTheCountryAsync(HttpClient reader) => InCountryAsync(reader, "SC", "marketplace");
}
