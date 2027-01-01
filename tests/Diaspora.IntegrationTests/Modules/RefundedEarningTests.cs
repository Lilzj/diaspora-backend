using System.Net;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Infrastructure.Hosting;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a creator earned from a payment that is given back, over real HTTP (1 Jan 2027): the earning goes back with the
/// payment for as long as it has not reached their wallet, and not after that.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class RefundedEarningTests : PlacementTestBase
{
    /// <summary>A day longer than an earning waits before it is paid out.</summary>
    private static readonly TimeSpan LongEnough = TimeSpan.FromDays(31);

    private const string AllOfIt = "The person who paid got their money back.";

    public RefundedEarningTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Before it is paid out ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_earning_goes_back_with_the_gift_it_came_from()
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);
        (await EarningAsync(creator)).Should().Be(new Earning("Pending", 1_000, 1_000, null));

        await RefundAsync(gift, null);

        (await EarningAsync(creator)).Should().Be(new Earning("Refunded", 1_000, 1_000, AllOfIt));
        (await SummaryAsync(creator)).Should().Be(new Summary(Lifetime: 0, Pending: 0, Available: 0, Reversed: 1_000, 0, 0));

        await PayOutAsync();

        (await PaidOutAsync(creator)).Should().BeEmpty();
        (await EarningAsync(creator)).State.Should().Be("Refunded");
    }

    [Fact]
    public async Task What_is_left_of_a_gift_is_still_paid_out()
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);

        await RefundAsync(gift, 4m);
        (await EarningAsync(creator)).Should().Be(
            new Earning("Pending", 600, 600, "The person who paid got 4.00 USD back."));

        await RefundAsync(gift, 3m);
        (await EarningAsync(creator)).Should().Be(
            new Earning("Pending", 300, 300, "The person who paid got 7.00 USD back."));
        (await SummaryAsync(creator)).Should().Be(new Summary(Lifetime: 300, Pending: 300, Available: 0, Reversed: 0, 300, 100));

        await PayOutAsync();

        (await PaidOutAsync(creator)).Should().Equal(300);
        (await EarningAsync(creator)).Should().Be(
            new Earning("Available", 300, 300, "The person who paid got 7.00 USD back."));
    }

    [Fact]
    public async Task A_gift_given_back_in_parts_leaves_nothing_to_pay_out()
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);

        await RefundAsync(gift, 4m);
        await RefundAsync(gift, null);
        await PayOutAsync();

        (await EarningAsync(creator)).Should().Be(new Earning("Refunded", 600, 600, AllOfIt));
        (await PaidOutAsync(creator)).Should().BeEmpty();
    }

    /// <summary>The creator's share is taken down in step with the payment, whatever their share of it is.</summary>
    [Fact]
    public async Task A_share_of_a_purchase_goes_back_in_step_with_the_purchase()
    {
        var creator = await CreatorAsync();
        var (buyer, bicycle, _) = await SellerOfTwoAsync();
        var bought = await BuyAndPayAsync(buyer, bicycle);
        await EarnsFromAsync(creator, bought, share: bought.MinorUnits * 7 / 10);

        await RefundAsync(bought.Payment, 1m);

        var left = bought.MinorUnits - 100;
        (await EarningAsync(creator)).Should().Be(new Earning(
            "Pending", bought.MinorUnits * 7 / 10 * left / bought.MinorUnits, left, "The person who paid got 1.00 USD back."));

        await RefundAsync(bought.Payment, null);

        (await EarningAsync(creator)).State.Should().Be("Refunded");
    }

    // ── Whichever comes first ────────────────────────────────────────────────────────────────

    /// <summary>Word of a refund can be late, so a payout asks for itself what is left.</summary>
    [Theory]
    [InlineData(4, 600, "Available")]
    [InlineData(10, null, "Refunded")]
    public async Task A_payout_that_comes_before_word_of_the_refund_pays_what_is_left(
        int refund, int? paid, string state)
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);

        await RefundAsync(gift, refund, tell: false);
        await PayOutAsync(tell: false);

        (await PaidOutAsync(creator)).Should().Equal(paid is { } sum ? [sum] : []);
        var before = await EarningAsync(creator);
        before.State.Should().Be(state);

        await Factory.DrainOutboxAsync();

        (await EarningAsync(creator)).Should().Be(before, "it was told what it knew already");
    }

    /// <summary>The money may be on its way back, so nobody can say yet whose it is.</summary>
    [Fact]
    public async Task An_earning_waits_while_the_provider_has_not_answered_for_a_refund()
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);
        Factory.Provider.AnswersNextRefund(gift, PaymentGatewayResult.Unavailable("No answer."));
        await RefundAsync(gift, 4m, HttpStatusCode.ServiceUnavailable);

        await PayOutAsync();

        (await PaidOutAsync(creator)).Should().BeEmpty();
        (await EarningAsync(creator)).Should().Be(new Earning("Pending", 1_000, 1_000, null));

        await RefundAsync(gift, 4m);
        await PayOutAsync();

        (await PaidOutAsync(creator)).Should().Equal(600);
    }

    // ── After it is paid out ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(4)]
    [InlineData(null)]
    public async Task What_has_reached_a_creators_wallet_stays_there(int? refund)
    {
        var creator = await CreatorAsync();
        var gift = await GiveAsync(creator, 10m, LongEnough);
        await PayOutAsync();

        await RefundAsync(gift, refund);
        await PayOutAsync();

        (await EarningAsync(creator)).Should().Be(new Earning("Available", 1_000, 1_000, null));
        (await PaidOutAsync(creator)).Should().Equal(1_000);
        (await BalanceAsync(creator)).Should().Be(1_000);
    }

    /// <summary>One person's refund is nothing to anybody else.</summary>
    [Fact]
    public async Task A_refund_leaves_the_other_gifts_as_they_are()
    {
        var (creator, other) = (await CreatorAsync(), await CreatorAsync());
        var gift = await GiveAsync(creator, 10m);
        await GiveAsync(other, 10m);

        await RefundAsync(gift, null);

        (await EarningAsync(creator)).State.Should().Be("Refunded");
        (await EarningAsync(other)).Should().Be(new Earning("Pending", 1_000, 1_000, null));
    }

    // ── What people do ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A creator, on a platform that has earned something of its own. Without that, a payout of too much would be
    /// refused for want of money, and a test would pass for the wrong reason.
    /// </summary>
    private async Task<ListingPerson> CreatorAsync()
    {
        var customer = await BuyerAsync();
        var payment = (await DataAsync(await customer.PostAsync($"{Financial}/payment-intents", new
        {
            amount = 50m,
            currency = "USD",
            methodKind = "Card",
            description = "Something that was paid for"
        }))).GetProperty("paymentIntentId").GetGuid();
        await PayAsync(new BoughtPlacement(Guid.Empty, payment, 5_000));

        var creator = await BuyerAsync();
        await creator.GetAsync("/api/v1/creators/me");

        return creator;
    }

    /// <summary>Somebody gives a creator money, and the creator has heard. Says which payment it was.</summary>
    private async Task<Guid> GiveAsync(ListingPerson creator, decimal amount, TimeSpan ago = default)
    {
        var giver = await BuyerAsync();

        return await AgoAsync(ago, async () =>
        {
            var payment = (await DataAsync(await giver.PostAsync($"{Financial}/donations", new
            {
                amount,
                currency = "USD",
                beneficiaryType = "Member",
                beneficiaryId = creator.Id,
                methodKind = "Card"
            }))).GetProperty("payment").GetProperty("paymentIntentId").GetGuid();

            await PayAsync(new BoughtPlacement(Guid.Empty, payment, (long)(amount * 100)));

            return payment;
        });
    }

    /// <summary>
    /// A creator has a share in something that somebody bought. The rate for that is set to nothing until the owner
    /// of the platform says what it is, so the share is written down here.
    /// </summary>
    private Task EarnsFromAsync(ListingPerson creator, BoughtPlacement bought, long share) =>
        Factory.ChangeAsync(async db =>
        {
            var profile = await db.Set<CreatorProfile>().SingleAsync(row => row.UserId == creator.Id);
            var purchase = await db.Set<MonetizationPurchase>().AsNoTracking()
                .SingleAsync(row => row.PaymentIntentId == PaymentIntentId.From(bought.Payment));

            db.Add(CreatorEarning.Record(
                profile.Id,
                creator.Id,
                CreatorEarningSource.SponsoredContent,
                share,
                bought.MinorUnits,
                "USD",
                2,
                CreatorEarningReference.ForPurchase(purchase.Id.Value),
                "listing",
                Guid.NewGuid(),
                null,
                DateTimeOffset.UtcNow).Value);
        });

    private async Task RefundAsync(
        Guid payment, decimal? amount, HttpStatusCode answer = HttpStatusCode.OK, bool tell = true)
    {
        var refund = await (await StaffAsync("Admin")).PostAsync(
            $"{Financial}/payment-intents/{payment}/refunds", new { amount, reason = "Goodwill" });

        refund.StatusCode.Should().Be(answer, await refund.Content.ReadAsStringAsync());

        if (tell)
        {
            await Factory.DrainOutboxAsync();
        }
    }

    /// <summary>The platform pays out what has waited long enough, as it does every hour.</summary>
    private async Task PayOutAsync(bool tell = true)
    {
        await Factory.Services.GetServices<IHostedService>().OfType<CreatorLifecycleSweep>().Single()
            .RunOnceAsync(CancellationToken.None);

        if (tell)
        {
            await Factory.DrainOutboxAsync();
        }
    }

    // ── What a creator sees ──────────────────────────────────────────────────────────────────

    private sealed record Earning(string? State, long Share, long Paid, string? Reason);

    private sealed record Summary(
        long Lifetime, long Pending, long Available, long Reversed, long FromGifts, decimal GiftsPercentage);

    /// <summary>The one thing they earned.</summary>
    private static async Task<Earning> EarningAsync(ListingPerson creator)
    {
        var row = (await creator.GetAsync("/api/v1/creators/me/earnings")).GetProperty("items").EnumerateArray().Single();

        return new Earning(
            row.GetProperty("state").GetString(),
            row.GetProperty("amountMinorUnits").GetInt64(),
            row.GetProperty("grossMinorUnits").GetInt64(),
            row.TryGetProperty("stateReason", out var reason) ? reason.GetString() : null);
    }

    private static async Task<Summary> SummaryAsync(ListingPerson creator)
    {
        var read = await creator.GetAsync("/api/v1/creators/me/revenue/summary");
        var gifts = read.GetProperty("bySource").EnumerateArray()
            .Where(row => row.GetProperty("source").GetString() == "Donation")
            .ToList();

        return new Summary(
            read.GetProperty("lifetimeMinorUnits").GetInt64(),
            read.GetProperty("pendingMinorUnits").GetInt64(),
            read.GetProperty("availableMinorUnits").GetInt64(),
            read.GetProperty("reversedMinorUnits").GetInt64(),
            gifts.Sum(row => row.GetProperty("minorUnits").GetInt64()),
            gifts.Sum(row => row.GetProperty("sharePercentage").GetDecimal()));
    }

    /// <summary>What was paid into their wallet out of what they earned, in cents.</summary>
    private Task<List<long>> PaidOutAsync(ListingPerson creator) =>
        Factory.ReadAsync(async db => (await db.Set<FinancialTransaction>().AsNoTracking()
                .Where(row => row.InitiatedByUserId == creator.Id && row.TransactionType == TransactionType.Payout)
                .ToListAsync())
            .OrderBy(row => row.OccurredAt)
            .Select(row => row.Amount.MinorUnits)
            .ToList());

    private static async Task<long> BalanceAsync(ListingPerson creator) =>
        (await creator.GetAsync($"{Financial}/wallets/me")).EnumerateArray()
            .Sum(wallet => wallet.GetProperty("available").GetProperty("minorUnits").GetInt64());
}
