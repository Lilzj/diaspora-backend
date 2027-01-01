using System.Net;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Promotions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A discount code is used up by an order that is paid for, and by no other (1 Jan 2027). Somebody whose card was
/// declined had lost their code.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PlacementCodeTests : PromotedThingsTestBase
{
    /// <summary>A week higher up in search is 4.99, and a code takes a fifth off.</summary>
    private const long WithCode = 399;

    public PlacementCodeTests(PlacementWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("fails")]
    [InlineData("is called off")]
    [InlineData("runs out")]
    [InlineData("is called off with its promotion")]
    [InlineData("is closed with what it was for")]
    public async Task A_code_can_be_used_again_when_its_payment(string what)
    {
        var seller = await BuyerAsync();
        var (bicycle, lamp) = await TwoThingsAsync(seller);
        var code = await CodeAsync(perMember: 1);

        if (what is "runs out")
        {
            await AgoAsync(TimeSpan.FromDays(8), () => BuyAsync(seller, bicycle, code: code));
            await PlatformLooksAsync();
        }
        else
        {
            var bought = await BuyAsync(seller, bicycle, code: code);

            await (what switch
            {
                "fails" => ProviderReportsAsync("failed", bought),
                "is called off" => seller.SendAsync($"{Financial}/payment-intents/{bought.Payment}/cancel", new { }),
                "is called off with its promotion" => CallOffAsync(seller, bought),
                "is closed with what it was for" => LeaveAsync(seller, bicycle, "is removed"),
                _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way for an order to close.")
            });
            await Factory.DrainOutboxAsync();
        }

        var again = await BuyAsync(seller, lamp, code: code);

        again.MinorUnits.Should().Be(WithCode);
        (await UsesAsync(code)).Should().Be((1, 1));

        await PayAsync(again);

        (await StatusesAsync(seller, again)).Should().Equal("Active");
        await ShouldBeRefusedAsync(
            await OrderAsync(seller, lamp, code: code),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.PromotionAlreadyRedeemed);
    }

    /// <summary>The last of a limited number goes to whoever pays for it.</summary>
    [Fact]
    public async Task The_last_use_of_a_code_is_there_for_somebody_else_when_it_is_not_paid_for()
    {
        var first = await BuyerAsync();
        var second = await BuyerAsync();
        var (hers, _) = await TwoThingsAsync(first);
        var (his, _) = await TwoThingsAsync(second);
        var code = await CodeAsync(altogether: 1);
        var bought = await BuyAsync(first, hers, code: code);

        await ShouldBeRefusedAsync(
            await OrderAsync(second, his, code: code), HttpStatusCode.Conflict, FinancialErrorCodes.PromotionExhausted);

        await ProviderReportsAsync("failed", bought);

        (await BuyAsync(second, his, code: code)).MinorUnits.Should().Be(WithCode);
        (await UsesAsync(code)).Should().Be((1, 1));
    }

    /// <summary>More than one report about a payment gives a code back once.</summary>
    [Fact]
    public async Task A_code_is_given_back_once()
    {
        var seller = await BuyerAsync();
        var (bicycle, lamp) = await TwoThingsAsync(seller);
        var code = await CodeAsync(altogether: 2);
        var paid = await BuyAsync(seller, lamp, code: code);
        await PayAsync(paid);
        var failed = await BuyAsync(seller, bicycle, code: code);

        await ProviderReportsAsync("failed", failed);
        await ProviderReportsAsync("failed", failed);
        await CallOffAsync(seller, failed);
        await Factory.DrainOutboxAsync();

        (await UsesAsync(code)).Should().Be((1, 1), "one was paid for");
    }

    /// <summary>It was paid for with the code, so the code has been used. Returning the money does not change that.</summary>
    [Fact]
    public async Task A_code_stays_used_when_the_money_is_returned()
    {
        var seller = await BuyerAsync();
        var (bicycle, lamp) = await TwoThingsAsync(seller);
        var code = await CodeAsync(perMember: 1);
        var returned = await BuyAsync(seller, bicycle, code: code);
        await PayAsync(returned);

        (await ProviderReportsAsync("refunded", returned)).Should().Be("Applied");
        await Factory.DrainOutboxAsync();

        (await PurchasesAsync(seller, returned)).Should().Equal("Refunded");
        (await UsesAsync(code)).Should().Be((1, 1));
        await ShouldBeRefusedAsync(
            await OrderAsync(seller, lamp, code: code),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.PromotionAlreadyRedeemed);
    }

    /// <summary>It is not used yet, and it is not free either: the order it is on can still be paid for.</summary>
    [Fact]
    public async Task Somebody_whose_code_is_on_an_order_of_theirs_hears_that()
    {
        var seller = await BuyerAsync();
        var (bicycle, lamp) = await TwoThingsAsync(seller);
        var code = await CodeAsync(perMember: 1);
        var bought = await BuyAsync(seller, bicycle, code: code);

        await ShouldBeRefusedAsync(
            await OrderAsync(seller, lamp, code: code),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.PromotionOnAnotherOrder);
        (await QuoteAsync(seller, code)).Should().Be(FinancialErrorCodes.PromotionOnAnotherOrder);

        await PayAsync(bought);

        (await QuoteAsync(seller, code)).Should().Be(FinancialErrorCodes.PromotionAlreadyRedeemed);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static async Task<(PromotedThing Bicycle, PromotedThing Lamp)> TwoThingsAsync(ListingPerson seller) => (
        await PublishAsync(seller, "item"),
        new PromotedThing(MonetizationSubjectType.MarketplaceListing, await seller.ItemAsync("Lamp")));

    /// <summary>A fifth off, for as many as a test says. No route makes a code yet.</summary>
    private async Task<string> CodeAsync(int? altogether = null, int? perMember = null)
    {
        var code = $"FIFTH{Guid.NewGuid():N}"[..20].ToUpperInvariant();

        await Factory.ChangeAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;
            var promotion = Promotion.Define(
                PromotionId.New(),
                code,
                "A fifth off",
                PromotionKind.Coupon,
                Discount.OfPercentage(20m),
                DateWindow.ForDays(now.AddDays(-30), 60),
                now);
            promotion.SetLimits(altogether, perMember, now);
            promotion.Activate(now);
            db.Add(promotion);

            return Task.CompletedTask;
        });

        return code;
    }

    /// <summary>How often a code counts as used, and how many orders it is on.</summary>
    private Task<(int Counted, int OnOrders)> UsesAsync(string code) =>
        Factory.ReadAsync(async db =>
        {
            var promotion = await db.Set<Promotion>().AsNoTracking().SingleAsync(row => row.Code == code);

            return (
                promotion.RedeemedCount,
                await db.Set<PromotionRedemption>().AsNoTracking().CountAsync(row => row.PromotionId == promotion.Id));
        });

    /// <summary>What somebody reads who types a code before they order.</summary>
    private static async Task<string?> QuoteAsync(ListingPerson buyer, string code) =>
        (await DataAsync(await buyer.PostAsync(
            $"{Financial}/promotions/redeem", new { code, productCode = "marketplace.listing.boost.7d" })))
        .GetProperty("refusalCode").GetString();
}
