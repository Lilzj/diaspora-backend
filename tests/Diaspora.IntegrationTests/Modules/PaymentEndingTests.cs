using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Subscriptions;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// How a payment ends that was not simply made: somebody leaves the page, changes their mind, pays on a page that was
/// still open, or the provider cannot be reached (1 Jan 2027).
/// <para>
/// Whatever happens, nobody's money stays held for something that is over, money that was taken is written down, and
/// staff decide about giving it back.
/// </para>
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PaymentEndingTests : PlacementTestBase
{
    /// <summary>Longer than a payment waits, so that one from then can have run out.</summary>
    private static readonly TimeSpan EightDays = TimeSpan.FromDays(8);

    public PaymentEndingTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Leaving the page ─────────────────────────────────────────────────────────────────────

    /// <summary>A page is open for a day, and what it was for waited for a week. Said in Stripe's own words.</summary>
    [Fact]
    public async Task An_order_ends_with_the_page_it_was_to_be_paid_on()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var left = await BuyAsync(seller, bicycle);
        var page = await OpenAsync(seller, left);

        (await StripeReportsAsync("checkout.session.expired", left, page)).Should().Be("Applied");

        (await PaymentsAsync(seller, left)).Should().Equal("Cancelled");
        (await PurchasesAsync(seller, left)).Should().Equal("Cancelled");
        (await StatusesAsync(seller, left)).Should().Equal("Cancelled");
    }

    [Fact]
    public async Task A_page_that_was_left_for_another_takes_nothing_with_it()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        var first = await OpenAsync(seller, order);
        var second = await OpenAsync(seller, order);

        (await ReportAsync("cancelled", order, page: first)).Should().Be((HttpStatusCode.OK, "Ignored"));

        (await PaymentsAsync(seller, order)).Should().Equal("Pending");
        (await PurchasesAsync(seller, order)).Should().Equal("Pending");

        (await ReportAsync("authorized", order, hold: "hold-of-second", page: second)).Outcome.Should().Be("Applied");

        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
    }

    /// <summary>
    /// Which page a payment was opened on was not written down before this. One of those runs out after a week, as it
    /// always did.
    /// </summary>
    [Fact]
    public async Task A_payment_whose_page_nobody_wrote_down_is_left_to_run_out()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);

        (await ReportAsync("cancelled", order, page: "page-from-before")).Outcome.Should().Be("Ignored");

        (await PurchasesAsync(seller, order)).Should().Equal("Pending");
    }

    /// <summary>A hold does not last for ever, and then its provider says so without naming a page.</summary>
    [Fact]
    public async Task An_order_ends_when_the_money_that_was_held_for_it_has_gone_back()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        await AuthorizeAsync(seller, order);

        (await ReportAsync("cancelled", order)).Outcome.Should().Be("Applied");

        (await PaymentsAsync(seller, order)).Should().Equal("Cancelled");
        (await PurchasesAsync(seller, order)).Should().Equal("Cancelled");
    }

    [Fact]
    public async Task A_payment_that_has_run_out_is_not_opened_again()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await AgoAsync(EightDays, () => BuyAsync(seller, bicycle));

        var opened = await AuthorizeAsync(seller, order);

        opened.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await opened.Content.ReadAsStringAsync()).Should().Contain(FinancialErrorCodes.PaymentIntentExpired);
    }

    // ── Changing one's mind ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// The money goes back at once, and not when the provider tires of holding it. When it was taken before, and the
    /// answer was lost, it has bought what it was for. When nobody can tell, nothing is changed.
    /// </summary>
    [Theory]
    [InlineData(MoneyAtProvider.Held, HttpStatusCode.OK, "Cancelled", "Cancelled")]
    [InlineData(MoneyAtProvider.Lapsed, HttpStatusCode.OK, "Cancelled", "Cancelled")]
    [InlineData(MoneyAtProvider.TakenLongAgo, HttpStatusCode.Conflict, "Captured", "Active")]
    [InlineData(MoneyAtProvider.Unknown, HttpStatusCode.ServiceUnavailable, "Authorized", "Scheduled")]
    public async Task Whoever_stops_a_payment_gets_back_what_is_held_for_it(
        MoneyAtProvider money, HttpStatusCode answer, string payment, string promotion)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        await AuthorizeAsync(seller, order);
        Factory.Provider.Has(order.Payment, money);

        var stopped = await StopAsync(seller, order);

        stopped.StatusCode.Should().Be(answer);
        Factory.Provider.LetGoOf(order.Payment).Should().HaveCount(money is MoneyAtProvider.Held ? 1 : 0);
        (await PaymentsAsync(seller, order)).Should().Equal(payment);
        (await StatusesAsync(seller, order)).Should().Equal(promotion);
    }

    /// <summary>What is paid on a page that could not be closed is given back once its provider says so.</summary>
    [Theory]
    [InlineData(MoneyAtProvider.Held, 1)]
    [InlineData(MoneyAtProvider.Unknown, 0)]
    public async Task Whoever_stops_a_payment_cannot_pay_it_on_the_page_that_was_open(MoneyAtProvider money, int closed)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        var page = await OpenAsync(seller, order);
        Factory.Provider.Has(order.Payment, money);

        (await StopAsync(seller, order)).StatusCode.Should().Be(HttpStatusCode.OK);

        Factory.Provider.LetGoOf(order.Payment).Should().Equal(Enumerable.Repeat(page, closed));
        (await PaymentsAsync(seller, order)).Should().Equal("Cancelled");
    }

    // ── Paying for something that is over ────────────────────────────────────────────────────

    /// <summary>A page stays open for a while after the payment is over, and somebody can pay on it.</summary>
    [Theory]
    [InlineData("was stopped", "Cancelled")]
    [InlineData("was declined", "Failed")]
    [InlineData("ran out", "Expired")]
    public async Task Money_held_for_a_payment_goes_back_when_it(string ending, string status)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var over = await OverAsync(seller, bicycle, ending);

        (await ReportAsync("authorized", over, hold: "hold-too-late")).Should().Be((HttpStatusCode.OK, "Applied"));

        Factory.Provider.LetGoOf(over.Payment).Should().Equal("hold-too-late");
        Factory.Provider.CapturesOf(over.Payment).Should().BeEmpty();
        (await PaymentsAsync(seller, over)).Should().Equal(status);
        (await AskedToReturnAsync(over.Payment)).Should().BeEmpty();
    }

    /// <summary>
    /// It was called off here, and its provider has the money. So the books say that it arrived, and staff are asked to
    /// return it. They cannot return money that nobody wrote down.
    /// </summary>
    [Theory]
    [InlineData("was stopped", "captured")]
    [InlineData("was declined", "captured")]
    [InlineData("ran out", "captured")]
    [InlineData("was stopped", "authorized")]
    public async Task Staff_are_asked_to_return_money_taken_for_an_order_when_it(string ending, string report)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var over = await OverAsync(seller, bicycle, ending);
        Factory.Provider.Has(over.Payment, MoneyAtProvider.TakenLongAgo);

        (await ReportAsync(report, over, hold: "hold-too-late")).Should().Be((HttpStatusCode.OK, "Applied"));

        (await PaymentsAsync(seller, over)).Should().Equal("Captured");
        (await PurchasesAsync(seller, over)).Should().NotEqual(["Completed"]);
        (await BookedAsync(over.Payment)).Should().Equal(over.MinorUnits);

        var staff = await StaffAsync("Admin");
        var asked = (await AskedToReturnAsync(over.Payment)).Should().ContainSingle().Which;
        await staff.SendAsync($"{Financial}/operations/refund-requests/{asked}/decide", new { approve = true });

        (await PaymentsAsync(seller, over)).Should().Equal("Refunded");
    }

    /// <summary>
    /// Nothing here waits for such a payment, so nobody would find out that it had arrived after all. One that is simply
    /// made is nothing for staff.
    /// </summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task Staff_are_asked_to_return_money_taken_for_a_payment_of_its_own_if_it_was_stopped(
        bool wasStopped, int asked)
    {
        var buyer = await BuyerAsync();
        var payment = await PaymentAsync(buyer, "payment-intents", new { description = "Something small" });
        await OpenAsync(buyer, payment);

        if (wasStopped)
        {
            (await StopAsync(buyer, payment)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await ReportAsync("captured", payment)).Outcome.Should().Be("Applied");

        (await BookedAsync(payment.Payment)).Should().Equal(payment.MinorUnits);
        (await AskedToReturnAsync(payment.Payment)).Should().HaveCount(asked);
    }

    /// <summary>It is their own balance, so the money is where it belongs whenever it comes.</summary>
    [Fact]
    public async Task Money_taken_for_a_deposit_that_was_stopped_is_in_the_balance()
    {
        var buyer = await BuyerAsync();
        var over = await PaymentAsync(buyer, "wallets/me/deposits", new { });
        (await StopAsync(buyer, over)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await ReportAsync("captured", over)).Outcome.Should().Be("Applied");

        (await BookedAsync(over.Payment)).Should().Equal(over.MinorUnits);
        (await AskedToReturnAsync(over.Payment)).Should().BeEmpty();
    }

    /// <summary>A gift is still to be given, and a subscription still goes on, so that money has something to pay for.</summary>
    [Theory]
    [InlineData("a donation", 0)]
    [InlineData("a contribution", 0)]
    [InlineData("a subscription", 0)]
    [InlineData("a subscription that has ended", 1)]
    public async Task Staff_are_asked_to_return_money_only_if_nothing_needs_it_when_it_was_for(string what, int asked)
    {
        var buyer = await BuyerAsync();
        var staff = await StaffAsync("Admin");
        var currency = what == "a contribution" ? "GBP" : "USD";
        var over = what switch
        {
            "a donation" => await GiveAsync(buyer, "donations", new { beneficiaryType = "Platform", currency }),
            "a contribution" => await GiveAsync(
                buyer, "contributions", new { fundCode = "community.fund", kind = "Monetary", currency }),
            _ => await SubscribeAsync(buyer)
        };
        (await StopAsync(buyer, over)).StatusCode.Should().Be(HttpStatusCode.OK);

        if (what == "a subscription that has ended")
        {
            await DataAsync(await staff.PostAsync(
                $"{Financial}/subscriptions/{over.Id}/cancel", new { immediately = true, reason = "They asked for it." }));
        }

        (await ReportAsync("captured", over, currency: currency)).Outcome.Should().Be("Applied");

        (await BookedAsync(over.Payment)).Should().Equal(over.MinorUnits);
        (await AskedToReturnAsync(over.Payment)).Should().HaveCount(asked);
    }

    [Fact]
    public async Task Whoever_pays_on_two_pages_is_charged_once()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        var first = await OpenAsync(seller, order);
        var second = await OpenAsync(seller, order);

        (await ReportAsync("authorized", order, hold: "hold-of-first", page: first)).Outcome.Should().Be("Applied");
        (await ReportAsync("authorized", order, hold: "hold-of-second", page: second)).Outcome.Should().Be("Applied");

        // The same again about the money that paid for it, which is not given back.
        (await ReportAsync("authorized", order, hold: "hold-of-first", page: first)).Outcome.Should().Be("Refused");

        Factory.Provider.LetGoOf(order.Payment).Should().Equal("hold-of-second");
        Factory.Provider.CapturesOf(order.Payment).Should().ContainSingle();
        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
    }

    /// <summary>The first card was declined and the second was not, and the news of the two came the other way round.</summary>
    [Fact]
    public async Task A_payment_that_was_made_does_not_fail_afterwards()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAndPayAsync(seller, bicycle);

        (await ReportAsync("failed", order)).Outcome.Should().Be("Refused");

        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
    }

    /// <summary>
    /// The news that money was held can come after the news that it was taken. It is the same money, so it is not given
    /// back. What happens when the two come at the same moment is in <see cref="PostgresRaceTests"/>.
    /// </summary>
    [Fact]
    public async Task A_payment_is_made_once_when_the_news_of_it_comes_the_other_way_round()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        var page = await OpenAsync(seller, order);

        (await ReportAsync("captured", order, hold: "hold")).Outcome.Should().Be("Applied");
        (await ReportAsync("authorized", order, hold: "hold", page: page)).Outcome.Should().Be("Refused");
        (await ReportAsync("captured", order, hold: "hold")).Outcome.Should().Be("Refused");

        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
        (await BookedAsync(order.Payment)).Should().Equal(order.MinorUnits);
        Factory.Provider.CapturesOf(order.Payment).Should().BeEmpty();
        Factory.Provider.LetGoOf(order.Payment).Should().BeEmpty();
    }

    /// <summary>
    /// The balance that it was to go into has been closed. A payment that said it was made would look finished, with
    /// its money in no book, so it does not, and somebody has to look.
    /// </summary>
    [Fact]
    public async Task Money_that_cannot_be_written_down_does_not_make_a_payment()
    {
        var buyer = await BuyerAsync();
        var deposit = await PaymentAsync(buyer, "wallets/me/deposits", new { });
        await OpenAsync(buyer, deposit);
        await CloseBalanceAsync(buyer);

        (await ReportAsync("captured", deposit)).Should().Be((HttpStatusCode.OK, "CaptureFailed"));

        (await BookedAsync(deposit.Payment)).Should().BeEmpty();
        (await PaymentsAsync(buyer, deposit)).Should().Equal("Pending");
    }

    // ── A provider that does not answer ──────────────────────────────────────────────────────

    /// <summary>
    /// Nobody knows whether the money was taken, so nothing is written down and the provider tells it again later. A
    /// payment that has failed is over for good, and this one had only been unlucky.
    /// </summary>
    [Theory]
    [InlineData("the order waits for it", false)]
    [InlineData("the payment was stopped", true)]
    [InlineData("the promotion was called off", true)]
    public async Task A_report_is_heard_again_when_its_provider_could_not_be_reached_and(string what, bool isOver)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);

        if (what == "the payment was stopped")
        {
            (await StopAsync(seller, order)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else if (what == "the promotion was called off")
        {
            await DataAsync(await seller.Client.DeleteAsync($"{Financial}/placements/{order.Id}"));
        }

        var before = await PaymentsAsync(seller, order);
        var report = Guid.NewGuid().ToString("N");
        Factory.Provider.Has(order.Payment, MoneyAtProvider.Unknown);

        (await ReportAsync("authorized", order, hold: "hold", eventId: report)).Status
            .Should().Be(HttpStatusCode.ServiceUnavailable);
        (await PaymentsAsync(seller, order)).Should().Equal(before);

        Factory.Provider.Has(order.Payment, MoneyAtProvider.Held);

        (await ReportAsync("authorized", order, hold: "hold", eventId: report)).Should().Be((HttpStatusCode.OK, "Applied"));
        (await PaymentsAsync(seller, order)).Should().Equal(isOver ? "Cancelled" : "Captured");
        (await StatusesAsync(seller, order)).Should().Equal(isOver ? "Cancelled" : "Active");
        Factory.Provider.LetGoOf(order.Payment).Should().HaveCount(isOver ? 1 : 0);
    }

    /// <summary>The money was taken, and the answer that said so did not arrive, or is long forgotten.</summary>
    [Theory]
    [InlineData(MoneyAtProvider.TakenUnheard)]
    [InlineData(MoneyAtProvider.TakenLongAgo)]
    public async Task Money_that_was_taken_without_a_clear_answer_pays_for_the_order(MoneyAtProvider money)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        Factory.Provider.Has(order.Payment, money);

        (await ReportAsync("authorized", order, hold: "hold")).Should().Be((HttpStatusCode.OK, "Applied"));

        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
        (await BookedAsync(order.Payment)).Should().Equal(order.MinorUnits);
    }

    /// <summary>No answer is not a refusal, so what is held stays held until somebody knows more.</summary>
    [Theory]
    [InlineData(MoneyAtProvider.Unknown)]
    [InlineData(MoneyAtProvider.HeldUnheard)]
    public async Task A_payment_that_could_not_be_taken_for_want_of_an_answer_can_be_taken_later(MoneyAtProvider money)
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var order = await BuyAsync(seller, bicycle);
        await AuthorizeAsync(seller, order);
        Factory.Provider.Has(order.Payment, money);

        (await TakeAsync(seller, order)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await PaymentsAsync(seller, order)).Should().Equal("Authorized");
        Factory.Provider.LetGoOf(order.Payment).Should().BeEmpty();

        Factory.Provider.Has(order.Payment, MoneyAtProvider.Held);

        (await TakeAsync(seller, order)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PaymentsAsync(seller, order)).Should().Equal("Captured");
        (await StatusesAsync(seller, order)).Should().Equal("Active");
    }

    // ── What people do ───────────────────────────────────────────────────────────────────────

    /// <summary>Whoever pays is sent to a page for it, and to another each time they come back. Says which.</summary>
    private async Task<string> OpenAsync(ListingPerson buyer, BoughtPlacement order)
    {
        var page = $"page-{Guid.NewGuid():N}";
        Factory.Provider.SendsTo(order.Payment, page);

        var opened = await AuthorizeAsync(buyer, order);
        opened.StatusCode.Should().Be(HttpStatusCode.OK);

        return page;
    }

    private static Task<HttpResponseMessage> AuthorizeAsync(ListingPerson buyer, BoughtPlacement order) =>
        buyer.PostAsync($"{Financial}/payment-intents/{order.Payment}/authorize", new { });

    private static Task<HttpResponseMessage> TakeAsync(ListingPerson buyer, BoughtPlacement order) =>
        buyer.PostAsync($"{Financial}/payment-intents/{order.Payment}/capture", new { });

    private static Task<HttpResponseMessage> StopAsync(ListingPerson buyer, BoughtPlacement order) =>
        buyer.PostAsync($"{Financial}/payment-intents/{order.Payment}/cancel", new { });

    private async Task CloseBalanceAsync(ListingPerson person)
    {
        var balance = (await person.GetAsync($"{Financial}/wallets/me?currency=USD")).EnumerateArray()
            .Single(one => one.GetProperty("walletType").GetString() == "Primary")
            .GetProperty("walletId").GetGuid();
        var staff = await StaffAsync("Admin");

        await DataAsync(await staff.Client.PutAsJsonAsync(
            $"{Financial}/wallets/{balance}/status",
            new { status = "Closed", reason = "They asked for it." }));
    }

    /// <summary>An order from eight days ago, whose payment is over.</summary>
    private async Task<BoughtPlacement> OverAsync(ListingPerson buyer, PromotedThing thing, string ending)
    {
        var order = await AgoAsync(EightDays, () => BuyAsync(buyer, thing));

        switch (ending)
        {
            case "was stopped":
                (await StopAsync(buyer, order)).StatusCode.Should().Be(HttpStatusCode.OK);
                break;
            case "was declined":
                (await ReportAsync("failed", order)).Outcome.Should().Be("Applied");
                break;
            default:
                await PlatformLooksAsync();
                break;
        }

        return order;
    }

    /// <summary>A payment of 25 dollars that is no order. There is nothing that was bought with it.</summary>
    private static async Task<BoughtPlacement> PaymentAsync(ListingPerson buyer, string what, object details)
    {
        var body = JsonSerializer.SerializeToNode(details)!.AsObject();
        body["amount"] = 25m;
        body["currency"] = "USD";
        body["methodKind"] = "Card";
        body["idempotencyKey"] = Guid.NewGuid().ToString("N");

        var started = await DataAsync(await buyer.PostAsync($"{Financial}/{what}", body));

        return new BoughtPlacement(Guid.Empty, started.GetProperty("paymentIntentId").GetGuid(), 2_500);
    }

    private static async Task<BoughtPlacement> GiveAsync(ListingPerson giver, string what, object details)
    {
        var body = JsonSerializer.SerializeToNode(details)!.AsObject();
        body["amount"] = 25m;
        body["methodKind"] = "Card";

        var gift = await DataAsync(await giver.PostAsync($"{Financial}/{what}", body));

        return new BoughtPlacement(
            Guid.Empty, gift.GetProperty("payment").GetProperty("paymentIntentId").GetGuid(), 2_500);
    }

    private async Task<BoughtPlacement> SubscribeAsync(ListingPerson subscriber)
    {
        var id = (await DataAsync(await subscriber.PostAsync(
            $"{Financial}/subscriptions",
            new { planCode = "premium.monthly", withTrial = false, methodKind = "Card" }))).GetProperty("subscriptionId").GetGuid();

        return await Factory.ReadAsync(async db =>
        {
            var subscription = await db.Set<Subscription>().AsNoTracking()
                .SingleAsync(one => one.Id == SubscriptionId.From(id));
            var payment = await db.Set<PaymentIntent>().AsNoTracking()
                .SingleAsync(one => one.Id == subscription.LastPaymentIntentId!);

            return new BoughtPlacement(id, payment.Id.Value, payment.AmountMinorUnits);
        });
    }

    // ── What the provider says ───────────────────────────────────────────────────────────────

    /// <param name="hold">What the provider calls the money, when it tells about some.</param>
    /// <param name="page">The page that it is about, when it is about one.</param>
    private Task<(HttpStatusCode Status, string? Outcome)> ReportAsync(
        string what,
        BoughtPlacement order,
        string? hold = null,
        string? page = null,
        string? eventId = null,
        string currency = "USD")
    {
        var body = JsonSerializer.Serialize(new
        {
            eventKind = what,
            externalReference = order.Payment.ToString(),
            providerReference = hold,
            pageReference = page,
            eventId = eventId ?? Guid.NewGuid().ToString("N"),
            amountMinorUnits = order.MinorUnits,
            currency
        });

        return DeliverAsync(
            SimulatedPaymentGateway.ProviderName,
            body,
            SimulatedPaymentWebhookProcessor.SignatureHeader,
            SimulatedPaymentWebhookProcessor.Sign(body));
    }

    /// <summary>The same from Stripe, about a page of its own that nobody has paid on.</summary>
    private async Task<string?> StripeReportsAsync(string what, BoughtPlacement order, string page)
    {
        var body = JsonSerializer.Serialize(new
        {
            id = $"evt_{Guid.NewGuid():N}",
            type = what,
            data = new
            {
                @object = new
                {
                    id = page,
                    client_reference_id = order.Payment.ToString("N"),
                    payment_intent = (string?)null,
                    amount_total = order.MinorUnits,
                    currency = "usd",
                    status = "expired"
                }
            }
        });

        var moment = Factory.Clock.UtcNow.ToUnixTimeSeconds();
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(PlacementWebApplicationFactory.StripeSecret),
            Encoding.UTF8.GetBytes($"{moment}.{body}")));

        return (await DeliverAsync("stripe", body, "Stripe-Signature", $"t={moment},v1={signature}")).Outcome;
    }

    private async Task<(HttpStatusCode Status, string? Outcome)> DeliverAsync(
        string provider, string body, string header, string signature)
    {
        using var sender = Factory.CreateClient();
        using var report = new HttpRequestMessage(HttpMethod.Post, $"{Financial}/webhooks/{provider}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        report.Headers.Add(header, signature);

        var answer = await sender.SendAsync(report);
        await Factory.DrainOutboxAsync();

        return (
            answer.StatusCode,
            answer.IsSuccessStatusCode ? (await DataAsync(answer)).GetProperty("outcome").GetString() : null);
    }

    // ── What is written down ─────────────────────────────────────────────────────────────────

    /// <summary>What the ledger says arrived for a payment.</summary>
    private Task<List<long>> BookedAsync(Guid payment) =>
        Factory.ReadAsync(db => db.Set<FinancialTransaction>().AsNoTracking()
            .Where(one => one.Reference == $"capture:{payment:N}")
            .Select(one => one.AmountMinorUnits)
            .ToListAsync());

    /// <summary>The requests to return a payment that staff have before them.</summary>
    private async Task<List<Guid>> AskedToReturnAsync(Guid payment) =>
        [.. (await Factory.RefundsAskedForAsync(payment)).Select(request => request.Id.Value)];
}
