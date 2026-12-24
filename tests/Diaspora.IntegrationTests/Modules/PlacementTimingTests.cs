using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A promotion starts once it is paid for and its day has come, and it has all the days that were bought.
/// <para>
/// Somebody whose payment took two days lost two days of what they had bought, and somebody who bought a second
/// promotion to follow the first saw both of them end together (24 Dec 2026).
/// </para>
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PlacementTimingTests : PlacementTestBase
{
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    public PlacementTimingTests(PlacementWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_promotion_starts_when_it_is_paid_for_and_has_all_its_days()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (prompt, slow) = await AgoAsync(
            2 * Day, async () => (await BuyAndPayAsync(seller, bicycle), await BuyAsync(seller, lamp)));

        await PlatformLooksAsync();

        (await StatusesAsync(seller, prompt, slow)).Should().Equal("Active", "Scheduled");
        (await DaysForwardAsync(lamp)).Should().Be(0);

        await PayAsync(slow);

        (await StatusesAsync(seller, prompt, slow)).Should().Equal("Active", "Active");
        (await DaysForwardAsync(bicycle)).Should().Be(5);
        (await DaysForwardAsync(lamp)).Should().Be(7);
        (await ToldAsync(seller)).Should().Equal("Your Boost is live", "Your Boost is live");
    }

    [Theory]
    [InlineData("is declined", "Failed")]
    [InlineData("is called off", "Cancelled")]
    [InlineData("runs out", "Cancelled")]
    public async Task A_promotion_is_closed_when_its_payment(string what, string purchase)
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (paid, unpaid) = await AgoAsync(8 * Day, async () => (
            await BuyAndPayAsync(seller, bicycle, product: ItemMonth),
            await BuyAsync(seller, lamp, product: ItemMonth)));

        await (what switch
        {
            "is declined" => ProviderReportsAsync("failed", unpaid),
            "is called off" => seller.SendAsync($"{Financial}/payment-intents/{unpaid.Payment}/cancel", new { }),
            "runs out" => Task.CompletedTask,
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way for a payment to end.")
        });
        await PlatformLooksAsync();

        (await StatusesAsync(seller, paid, unpaid)).Should().Equal("Active", "Cancelled");
        (await PurchasesAsync(seller, paid, unpaid)).Should().Equal("Completed", purchase);
        (await DaysForwardAsync(bicycle)).Should().Be(22);
        (await DaysForwardAsync(lamp)).Should().Be(0);
        (await ToldAsync(seller)).Should().Equal("Your Premium is live");
    }

    [Fact]
    public async Task A_promotion_bought_to_follow_another_starts_when_that_one_ends()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (first, next, only) = await AgoAsync(7 * Day + TimeSpan.FromHours(1), async () => (
            await BuyAndPayAsync(seller, bicycle),
            await BuyAndPayAsync(seller, bicycle, startsAt: Factory.Clock.UtcNow + 7 * Day),
            await BuyAndPayAsync(seller, lamp)));

        (await StatusesAsync(seller, first, next, only)).Should().Equal("Active", "Scheduled", "Active");

        await PlatformLooksAsync();

        (await StatusesAsync(seller, first, next, only)).Should().Equal("Expired", "Active", "Expired");
        (await DaysForwardAsync(bicycle)).Should().Be(7);
        (await DaysForwardAsync(lamp)).Should().Be(0);
    }

    [Fact]
    public async Task A_free_promotion_waits_for_its_day_as_well()
    {
        var free = await FreeWeekAsync();
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (atOnce, later) = await AgoAsync(2 * Day, async () => (
            await BuyAsync(seller, bicycle, product: free),
            await BuyAsync(seller, lamp, startsAt: Factory.Clock.UtcNow + Day, product: free)));

        (await StatusesAsync(seller, atOnce, later)).Should().Equal("Active", "Scheduled");

        await PlatformLooksAsync();

        (await StatusesAsync(seller, atOnce, later)).Should().Equal("Active", "Active");
        (await DaysForwardAsync(bicycle)).Should().Be(5);
        (await DaysForwardAsync(lamp)).Should().Be(7);
    }

    /// <summary>One that still runs goes on for longer, and one that is over runs again from today.</summary>
    [Theory]
    [InlineData(3, 4 + 7)]
    [InlineData(9, 7)]
    public async Task More_days_for_a_promotion_count_from_its_end_or_from_today(int daysAgo, int daysLeft)
    {
        var unrenewed = Math.Max(0, 7 - daysAgo);
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (renewed, _) = await AgoAsync(
            daysAgo * Day, async () => (await BuyAndPayAsync(seller, bicycle), await BuyAndPayAsync(seller, lamp)));
        await PlatformLooksAsync();

        var more = await RenewAsync(seller, renewed);
        (await DaysForwardAsync(bicycle)).Should().Be(unrenewed);

        await PayAsync(more);

        (await StatusesAsync(seller, renewed)).Should().Equal("Active");
        (await DaysForwardAsync(bicycle)).Should().Be(daysLeft);
        (await DaysForwardAsync(lamp)).Should().Be(unrenewed);
    }

    /// <summary>The page it is paid on may still be open, so its provider can hold the money after that.</summary>
    [Fact]
    public async Task Nobody_is_charged_for_a_promotion_that_has_ended()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var wanted = await BuyAsync(seller, bicycle);
        var calledOff = await BuyAsync(seller, lamp);
        await CallOffAsync(seller, calledOff);

        var opened = await seller.PostAsync($"{Financial}/payment-intents/{calledOff.Payment}/authorize", new { });
        opened.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await opened.Content.ReadAsStringAsync()).Should().Contain("You have not been charged");

        await ProviderReportsAsync("authorized", wanted);
        await ProviderReportsAsync("authorized", calledOff);

        (await StatusesAsync(seller, wanted, calledOff)).Should().Equal("Active", "Cancelled");
        (await PaymentsAsync(seller, wanted, calledOff)).Should().Equal("Captured", "Cancelled");
        (await PurchasesAsync(seller, wanted, calledOff)).Should().Equal("Completed", "Cancelled");
        SimulatedPaymentGateway.Voided.Should().Contain(calledOff.Payment).And.NotContain(wanted.Payment);
    }

    [Fact]
    public async Task Money_that_was_taken_for_a_promotion_that_has_ended_waits_for_staff_to_return_it()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var wanted = await BuyAsync(seller, bicycle);
        var calledOff = await BuyAsync(seller, lamp);

        foreach (var bought in new[] { wanted, calledOff })
        {
            await seller.SendAsync($"{Financial}/payment-intents/{bought.Payment}/authorize", new { });
        }

        await CallOffAsync(seller, calledOff);

        foreach (var bought in new[] { wanted, calledOff })
        {
            (await ProviderReportsAsync("captured", bought)).Should().Be("Applied");
        }

        (await StatusesAsync(seller, wanted, calledOff)).Should().Equal("Active", "Cancelled");
        (await PaymentsAsync(seller, wanted, calledOff)).Should().Equal("Captured", "Captured");
        (await PurchasesAsync(seller, wanted, calledOff)).Should().Equal("Completed", "Cancelled");

        var staff = await StaffAsync("Admin");
        var request = (await staff.GetAsync($"{Financial}/operations/refund-requests")).EnumerateArray()
            .Single(row => new[] { wanted.Payment, calledOff.Payment }.Contains(row.GetProperty("paymentIntentId").GetGuid()));
        request.GetProperty("paymentIntentId").GetGuid().Should().Be(calledOff.Payment);
        request.GetProperty("reason").GetString().Should().Be("NotDelivered");

        await staff.SendAsync(
            $"{Financial}/operations/refund-requests/{request.GetProperty("refundRequestId").GetGuid()}/decide",
            new { approve = true });

        (await PaymentsAsync(seller, wanted, calledOff)).Should().Equal("Captured", "Refunded");
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("renew")]
    public async Task A_promotion_has_to_be_paid_for_before_its_buyer_can(string what)
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var paid = await BuyAndPayAsync(seller, bicycle);
        var unpaid = await BuyAsync(seller, lamp);

        await seller.SendAsync($"{Financial}/placements/{paid.Id}/{what}", ByCard());
        var refused = await seller.PostAsync($"{Financial}/placements/{unpaid.Id}/{what}", ByCard());

        refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await StatusesAsync(seller, unpaid)).Should().Equal("Scheduled");
    }

    /// <summary>Their days do not pass while nobody can see what is promoted, and a payment can still arrive.</summary>
    [Fact]
    public async Task What_staff_hide_and_put_back_gets_its_promotions_back()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var running = await BuyAndPayAsync(seller, bicycle);
        var slow = await BuyAsync(seller, bicycle);
        var unpaid = await BuyAsync(seller, bicycle);

        var reported = await HideAsync(ModerationContentTypes.MarketplaceListing, bicycle);
        await PayAsync(slow);

        (await StatusesAsync(seller, running, slow, unpaid)).Should().Equal("Paused", "Paused", "Paused");
        (await PaymentsAsync(seller, slow)).Should().Equal("Captured");

        await PutBackAsync(seller, reported);

        (await StatusesAsync(seller, running, slow, unpaid)).Should().Equal("Active", "Active", "Scheduled");
        (await DaysForwardAsync(bicycle)).Should().Be(7);
    }

    [Fact]
    public async Task A_promotion_ends_when_its_money_is_returned()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var kept = await BuyAndPayAsync(seller, bicycle);
        var returned = await BuyAndPayAsync(seller, lamp);

        (await ProviderReportsAsync("refunded", returned)).Should().Be("Applied");
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(seller, kept, returned)).Should().Equal("Active", "Refunded");
        (await PurchasesAsync(seller, kept, returned)).Should().Equal("Completed", "Refunded");
        (await DaysForwardAsync(bicycle)).Should().Be(7);
        (await DaysForwardAsync(lamp)).Should().Be(0);
    }

    private static async Task CallOffAsync(ListingPerson buyer, BoughtPlacement bought) =>
        await DataAsync(await buyer.Client.DeleteAsync($"{Financial}/placements/{bought.Id}"));

    /// <summary>The same week for nothing, which staff can offer.</summary>
    private async Task<string> FreeWeekAsync()
    {
        const string code = "marketplace.listing.welcome.7d";
        var staff = await StaffAsync("Admin");

        await DataAsync(await staff.Client.PutAsJsonAsync(
            $"{Financial}/operations/catalog",
            new
            {
                code,
                name = "A first week for nothing",
                description = "A week higher up in search for something new.",
                category = "BoostedListing",
                subjectType = "MarketplaceListing",
                priceAmount = 0m,
                currency = "USD",
                durationDays = 7,
                placementKind = "Boost",
                priorityWeight = 1.5m,
                activate = true
            },
            JsonOptions));

        return code;
    }
}
