using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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
            "is called off" => CancelPaymentAsync(seller, unpaid),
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

    /// <summary>A purchase from before 24 Dec 2026 was not closed together with its payment.</summary>
    [Fact]
    public async Task What_a_payment_left_open_when_it_ended_is_closed()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var waiting = await BuyAsync(seller, bicycle);
        var leftOpen = await BuyAsync(seller, lamp);
        await CancelPaymentAsync(seller, leftOpen);
        await OpenAgainAsync(leftOpen);

        await PlatformLooksAsync();

        (await StatusesAsync(seller, waiting, leftOpen)).Should().Equal("Scheduled", "Cancelled");
        (await PurchasesAsync(seller, waiting, leftOpen)).Should().Equal("Pending", "Cancelled");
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

    /// <summary>One that is bought meanwhile is weaker and ends sooner, and the first goes on after it.</summary>
    [Fact]
    public async Task The_strongest_promotion_counts_while_several_run()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        await BuyAndPayAsync(seller, bicycle, product: ItemMonth);
        await BuyAndPayAsync(seller, bicycle);
        await BuyAndPayAsync(seller, lamp);

        (await DaysForwardAsync(bicycle)).Should().Be(30);
        (await DaysForwardAsync(lamp)).Should().Be(7);
    }

    /// <summary>A message can arrive twice, and what it says can be over by then.</summary>
    [Fact]
    public async Task What_is_heard_again_about_a_promotion_that_has_ended_changes_nothing()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var before = await BuyAndPayAsync(seller, bicycle);
        var over = await BuyAndPayAsync(seller, lamp);
        await CallOffAsync(seller, before);
        await CallOffAsync(seller, over);
        await BuyAndPayAsync(seller, bicycle);

        await HearAgainAsync(before);
        await HearAgainAsync(over);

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

    /// <summary>
    /// One that waits for its payment and one that waits for its day are both scheduled, and only one of them starts by
    /// itself. Whoever bought them is told which is which, and nobody else.
    /// </summary>
    [Fact]
    public async Task Whoever_bought_a_promotion_can_see_whether_it_is_paid_for()
    {
        var tomorrow = Factory.Clock.UtcNow + Day;
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var unpaid = await BuyAsync(seller, bicycle);
        var later = await BuyAndPayAsync(seller, bicycle, startsAt: tomorrow);
        var free = await BuyAsync(seller, lamp, startsAt: tomorrow, product: await FreeWeekAsync());
        var running = await BuyAndPayAsync(seller, lamp);
        await RenewAsync(seller, running);

        (await StatusesAsync(seller, unpaid, later, free, running))
            .Should().Equal("Scheduled", "Scheduled", "Scheduled", "Active");

        var listed = (await seller.GetAsync($"{Financial}/placements/me")).EnumerateArray()
            .ToDictionary(row => row.GetProperty("placementId").GetGuid(), IsPaid);

        foreach (var (promotion, isPaid) in new[] { (unpaid, false), (later, true), (free, true), (running, true) })
        {
            listed[promotion.Id].Should().Be(isPaid);
            IsPaid(await seller.GetAsync($"{Financial}/placements/{promotion.Id}")).Should().Be(isPaid);
        }

        var visitor = await BuyerAsync();
        var seen = (await visitor.GetAsync($"{Financial}/placements/MarketplaceListing/{lamp.Id}")).EnumerateArray().ToList();

        seen.Should().ContainSingle();
        IsPaid(seen[0]).Should().BeNull();

        static bool? IsPaid(JsonElement promotion) =>
            promotion.TryGetProperty("isPaid", out var said) && said.ValueKind is not JsonValueKind.Null
                ? said.GetBoolean()
                : null;
    }

    /// <summary>They hear it while there is still time for more days, and once for every day it is to end on.</summary>
    [Fact]
    public async Task Whoever_bought_a_promotion_hears_a_few_days_ahead_that_it_ends()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (ending, _) = await AgoAsync(12 * Day, async () => (
            await BuyAndPayAsync(seller, bicycle), await BuyAndPayAsync(seller, lamp, product: ItemMonth)));

        var (told, toldWithMoreDays) = await AgoAsync(7 * Day, async () =>
        {
            await PlatformLooksAsync();
            await PlatformLooksAsync();
            var before = await ToldAsync(seller);

            await PayAsync(await RenewAsync(seller, ending));
            await PlatformLooksAsync();

            return (before, await ToldAsync(seller));
        });

        told.Should().Equal("Your Boost is live", "Your Premium is live", "Your Boost ends soon");
        toldWithMoreDays.Should().Equal(told);

        await PlatformLooksAsync();

        (await ToldAsync(seller)).Should().Equal([.. told, "Your Boost ends soon"]);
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

    /// <summary>What was paid for before is still paid for.</summary>
    [Theory]
    [InlineData("is declined", "Failed")]
    [InlineData("is called off", "Cancelled")]
    [InlineData("is returned", "Refunded")]
    public async Task A_promotion_runs_on_when_the_payment_for_more_days(string what, string purchase)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var running = await BuyAndPayAsync(seller, bicycle);
        var more = await RenewAsync(seller, running);

        await (what switch
        {
            "is declined" => ProviderReportsAsync("failed", more),
            "is called off" => CancelPaymentAsync(seller, more),
            "is returned" => PayAndReturnAsync(more),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way for a payment to end.")
        });
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(seller, running)).Should().Equal("Active");
        (await PurchasesAsync(seller, running, more)).Should().Equal("Completed", purchase);
        (await DaysForwardAsync(bicycle)).Should().BeGreaterThanOrEqualTo(7);
    }

    /// <summary>
    /// The page it is paid on may still be open, so its provider can hold the money after that, and is asked to let go
    /// of it. When the provider does not answer, the payment stays open for somebody to look at.
    /// </summary>
    [Theory]
    [InlineData(MoneyAtProvider.Held, "Applied", "Cancelled")]
    [InlineData(MoneyAtProvider.Lapsed, "Applied", "Cancelled")]
    [InlineData(MoneyAtProvider.Unknown, "CaptureFailed", "Authorized")]
    public async Task Nobody_is_charged_for_a_promotion_that_has_ended(
        MoneyAtProvider money, string outcome, string payment)
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var wanted = await BuyAsync(seller, bicycle);
        var calledOff = await BuyAsync(seller, lamp);
        await CallOffAsync(seller, calledOff);
        Factory.Provider.Has(calledOff.Payment, money);

        var opened = await seller.PostAsync($"{Financial}/payment-intents/{calledOff.Payment}/authorize", new { });
        opened.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await opened.Content.ReadAsStringAsync()).Should().Contain("You have not been charged");

        (await ProviderReportsAsync("authorized", wanted)).Should().Be("Applied");
        (await ProviderReportsAsync("authorized", calledOff)).Should().Be(outcome);

        (await StatusesAsync(seller, wanted, calledOff)).Should().Equal("Active", "Cancelled");
        (await PaymentsAsync(seller, wanted, calledOff)).Should().Equal("Captured", payment);
        (await PurchasesAsync(seller, wanted, calledOff)).Should().Equal("Completed", "Cancelled");
        SimulatedPaymentGateway.Voided.Should().NotContain(wanted.Payment);
        SimulatedPaymentGateway.Voided.Contains(calledOff.Payment).Should().Be(money is MoneyAtProvider.Held);
    }

    /// <summary>
    /// The provider says that it has taken the money. Or it says once more that it holds it, because nothing came of
    /// that here the first time, and it has taken the money since.
    /// </summary>
    [Theory]
    [InlineData("captured")]
    [InlineData("authorized")]
    public async Task Money_that_was_taken_for_a_promotion_that_has_ended_waits_for_staff_to_return_it(string report)
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var wanted = await BuyAsync(seller, bicycle);
        var calledOff = await BuyAsync(seller, lamp);

        foreach (var bought in new[] { wanted, calledOff })
        {
            if (report == "captured")
            {
                await seller.SendAsync($"{Financial}/payment-intents/{bought.Payment}/authorize", new { });
            }

            Factory.Provider.Has(bought.Payment, MoneyAtProvider.Taken);
        }

        await CallOffAsync(seller, calledOff);

        foreach (var bought in new[] { wanted, calledOff })
        {
            (await ProviderReportsAsync(report, bought)).Should().Be("Applied");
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

    private static async Task CancelPaymentAsync(ListingPerson buyer, BoughtPlacement bought) =>
        await buyer.SendAsync($"{Financial}/payment-intents/{bought.Payment}/cancel", new { });

    private async Task PayAndReturnAsync(BoughtPlacement bought)
    {
        await PayAsync(bought);
        await ProviderReportsAsync("refunded", bought);
    }

    /// <summary>Everything about a promotion is delivered once more, as after a stop in the middle of a delivery.</summary>
    private async Task HearAgainAsync(BoughtPlacement bought)
    {
        var id = bought.Id.ToString();

        await Factory.ChangeAsync(db => db.Set<OutboxMessage>()
            .Where(message => message.Payload.Contains(id))
            .ExecuteUpdateAsync(row => row.SetProperty(message => message.State, OutboxState.Pending)));
        (await Factory.DrainOutboxAsync()).Should().BeGreaterThan(0);
    }

    private Task OpenAgainAsync(BoughtPlacement bought)
    {
        var id = PlacementId.From(bought.Id);

        return Factory.ChangeAsync(async db =>
        {
            await db.Set<MonetizationPurchase>().Where(row => row.PlacementId == id)
                .ExecuteUpdateAsync(row => row.SetProperty(one => one.Status, PurchaseStatus.Pending));
            await db.Set<Placement>().Where(row => row.Id == id)
                .ExecuteUpdateAsync(row => row.SetProperty(one => one.Status, PlacementStatus.Scheduled));
        });
    }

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
