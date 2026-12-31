using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Giving money back, over real HTTP (1 Jan 2027): the provider is asked for the sum that is given back, one refund is
/// asked for once however often somebody presses, and it is in the books once whoever tells of it first.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class RefundTests : PlacementTestBase
{
    private static readonly TimeSpan AnHour = TimeSpan.FromHours(1);

    public RefundTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── What the provider is asked for ───────────────────────────────────────────────────────

    [Fact]
    public async Task The_provider_is_asked_for_each_part_that_is_given_back()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");

        (await RefundAsync(staff, payment, 4m)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RefundAsync(staff, payment, 3m)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await RefundAsync(staff, payment, null)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(400, 300, 800);
        Factory.Provider.RefundsOf(payment).Select(request => request.IdempotencyKey).Should()
            .OnlyHaveUniqueItems("a provider repeats its first answer to a key").And.NotContainNulls();
        (await BookedAsync(buyer)).Should().Equal(400, 300, 800);
        (await PaymentAsync(buyer, payment)).Should().Be(("Refunded", 1_500, 0));
    }

    [Fact]
    public async Task The_provider_is_asked_for_what_a_member_asked_for_and_staff_agreed_to()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var request = await AskForItBackAsync(buyer, payment, 4m);

        (await DecideAsync(await StaffAsync("Admin"), request, approve: true)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(400);
        (await BookedAsync(buyer)).Should().Equal(400);
        (await RequestAsync(buyer, request)).Status.Should().Be("Approved");
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 400, 1_100));
    }

    /// <summary>What may be given back is settled first, because the provider does as it is asked.</summary>
    [Theory]
    [InlineData(20)]
    [InlineData(11.01)]
    public async Task The_provider_is_not_asked_for_more_than_is_left(decimal amount)
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");
        await RefundAsync(staff, payment, 4m);

        var refused = await RefundAsync(staff, payment, amount);

        await ShouldBeAsync(refused, HttpStatusCode.Conflict, FinancialErrorCodes.RefundExceedsCaptured);
        Asked(payment).Should().Equal(400);
        (await BookedAsync(buyer)).Should().Equal(400);
    }

    /// <summary>Nobody can send the money, so nothing may say that it was sent.</summary>
    [Fact]
    public async Task A_payment_whose_provider_is_gone_is_not_refunded()
    {
        var (buyer, payment) = await PaidAsync(15m);
        await Factory.ChangeAsync(async db => await db.Set<PaymentIntent>()
            .Where(row => row.Id == PaymentIntentId.From(payment))
            .ExecuteUpdateAsync(row => row.SetProperty(intent => intent.GatewayProvider, "a provider of last year")));

        await ShouldBeAsync(
            await RefundAsync(await StaffAsync("Admin"), payment, 4m),
            HttpStatusCode.ServiceUnavailable,
            FinancialErrorCodes.PaymentGatewayUnknown);

        (await RefundStatesAsync(buyer, payment)).Should().BeEmpty();
        (await BookedAsync(buyer)).Should().BeEmpty();
    }

    // ── What the provider tells ──────────────────────────────────────────────────────────────

    /// <summary>A provider tells how much of a payment it has given back so far, not how much this time.</summary>
    [Fact]
    public async Task Parts_that_were_given_back_at_the_provider_are_each_in_the_books_once()
    {
        var (buyer, payment) = await PaidAsync(15m);

        (await ProviderGaveBackAsync(payment, 400)).Should().Be((HttpStatusCode.OK, "Applied"));
        (await ProviderGaveBackAsync(payment, 700)).Should().Be((HttpStatusCode.OK, "Applied"));
        (await ProviderGaveBackAsync(payment, 700)).Should().Be((HttpStatusCode.OK, "Applied"));
        (await ProviderGaveBackAsync(payment, 400)).Should().Be(
            (HttpStatusCode.OK, "Applied"), "it does not promise to tell them in order");
        (await ProviderGaveBackAsync(payment, 1_500)).Should().Be((HttpStatusCode.OK, "Applied"));

        (await BookedAsync(buyer)).Should().Equal(400, 300, 800);
        (await PaymentAsync(buyer, payment)).Should().Be(("Refunded", 1_500, 0));
        Asked(payment).Should().BeEmpty("the provider has done it already");
    }

    [Theory]
    [InlineData(4, 400)]
    [InlineData(null, 1_500)]
    public async Task A_refund_of_our_own_that_the_provider_tells_of_as_well_is_in_the_books_once(int? amount, long given)
    {
        var (buyer, payment) = await PaidAsync(15m);

        await RefundAsync(await StaffAsync("Admin"), payment, amount);
        (await ProviderGaveBackAsync(payment, given)).Should().Be((HttpStatusCode.OK, "Applied"));

        (await BookedAsync(buyer)).Should().Equal(given);
        (await PaymentAsync(buyer, payment)).Refunded.Should().Be(given);
    }

    /// <summary>
    /// The provider can tell of a refund before its answer to our asking has come. It is told to come back, which it
    /// does until it is told that all is well.
    /// </summary>
    [Fact]
    public async Task What_the_provider_tells_before_it_has_answered_waits_for_the_answer()
    {
        var (buyer, payment) = await PaidAsync(15m);
        (HttpStatusCode Status, string? Outcome) early = default;

        Factory.Provider.AnswersNextRefund(payment, async () =>
        {
            early = await ProviderGaveBackAsync(payment, 400, "evt-early-" + payment);

            return PaymentGatewayResult.Success("re_1", "succeeded");
        });

        (await RefundAsync(await StaffAsync("Admin"), payment, 4m)).StatusCode.Should().Be(HttpStatusCode.OK);

        early.Status.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ProviderGaveBackAsync(payment, 400, "evt-early-" + payment)).Should().Be((HttpStatusCode.OK, "Applied"));
        (await BookedAsync(buyer)).Should().Equal(400);
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 400, 1_100));
    }

    // ── When no answer comes ─────────────────────────────────────────────────────────────────

    /// <summary>The refund may have been made, so asking again is asking for the same one.</summary>
    [Fact]
    public async Task A_refund_nobody_answered_is_asked_for_again_as_the_same_one()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");
        Factory.Provider.AnswersNextRefund(payment, PaymentGatewayResult.Unavailable("No answer."));
        Factory.Provider.AnswersNextRefund(payment, () => throw new HttpRequestException("No answer."));

        await ShouldBeAsync(
            await RefundAsync(staff, payment, 4m),
            HttpStatusCode.ServiceUnavailable,
            FinancialErrorCodes.RefundUnanswered);
        await ShouldBeAsync(
            await RefundAsync(staff, payment, 4m),
            HttpStatusCode.ServiceUnavailable,
            FinancialErrorCodes.RefundUnanswered);

        (await BookedAsync(buyer)).Should().BeEmpty("nobody knows yet whether it was made");
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 0, 1_100), "what may be on its way is not left");
        (await RefundStatesAsync(buyer, payment)).Should().Equal("Pending");

        (await RefundAsync(staff, payment, 4m)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(400, 400, 400);
        Factory.Provider.RefundsOf(payment).Select(request => request.IdempotencyKey).Distinct().Should().ContainSingle();
        (await BookedAsync(buyer)).Should().Equal(400);
        (await RefundStatesAsync(buyer, payment)).Should().Equal("Succeeded");
    }

    /// <summary>The second asks for the same refund, and whichever answer is written down last changes nothing.</summary>
    [Fact]
    public async Task Two_people_who_press_at_once_make_one_refund()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var (one, other) = (await StaffAsync("Admin"), await StaffAsync("Admin"));
        HttpStatusCode second = default;

        Factory.Provider.AnswersNextRefund(payment, async () =>
        {
            second = (await RefundAsync(other, payment, 4m)).StatusCode;

            return PaymentGatewayResult.Success("re_1", "succeeded");
        });

        var first = await RefundAsync(one, payment, 4m);

        second.Should().Be(HttpStatusCode.OK);
        first.StatusCode.Should().Be(HttpStatusCode.Conflict);
        Factory.Provider.RefundsOf(payment).Select(request => request.IdempotencyKey).Distinct().Should().ContainSingle();
        (await BookedAsync(buyer)).Should().Equal(400);
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 400, 1_100));
    }

    /// <summary>Two sums cannot be told apart while nobody knows what became of the first.</summary>
    [Fact]
    public async Task Another_sum_waits_until_the_first_is_answered()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");
        Factory.Provider.AnswersNextRefund(payment, PaymentGatewayResult.Unavailable("No answer."));
        await RefundAsync(staff, payment, 4m);

        var refused = await RefundAsync(staff, payment, 5m);

        await ShouldBeAsync(refused, HttpStatusCode.Conflict, FinancialErrorCodes.RefundUnderWay, "4.00 USD");
        Asked(payment).Should().Equal(400);
        (await BookedAsync(buyer)).Should().BeEmpty();
    }

    /// <summary>A provider forgets a key after a day, so by then it is asked first whether it has made the refund.</summary>
    [Fact]
    public async Task A_refund_left_unanswered_for_an_hour_is_looked_for_before_it_is_made()
    {
        var staff = await StaffAsync("Admin");
        var (buyer, payment) = await PaidAsync(15m);
        await LeftUnansweredAsync(payment, () => RefundAsync(staff, payment, 4m));

        (await RefundAsync(staff, payment, null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var asked = Factory.Provider.RefundsOf(payment);
        asked.Select(request => request.MayHaveHappened).Should().Equal(false, true);
        asked.Select(request => request.RefundId).Distinct().Should().ContainSingle().Which.Should().NotBeNull();
        asked.Select(request => request.IdempotencyKey).Should().OnlyHaveUniqueItems();
        Asked(payment).Should().Equal(400, 400);
        (await BookedAsync(buyer)).Should().Equal(400);
    }

    /// <summary>Nobody waits for the answer any more, so what the provider tells is the answer.</summary>
    [Theory]
    [InlineData(400, new long[] { 400 }, "Succeeded")]
    [InlineData(700, new long[] { 400, 300 }, "Succeeded")]
    [InlineData(100, new long[] { 100 }, "Pending")]
    public async Task What_the_provider_tells_later_settles_a_refund_left_unanswered(
        long given, long[] booked, string ours)
    {
        var staff = await StaffAsync("Admin");
        var (buyer, payment) = await PaidAsync(15m);
        await LeftUnansweredAsync(payment, () => RefundAsync(staff, payment, 4m));

        (await ProviderGaveBackAsync(payment, given)).Should().Be((HttpStatusCode.OK, "Applied"));

        (await BookedAsync(buyer)).Should().Equal(booked);
        (await PaymentAsync(buyer, payment)).Refunded.Should().Be(given);
        (await RefundStatesAsync(buyer, payment)).Should().Contain(ours);
    }

    // ── A member's request ───────────────────────────────────────────────────────────────────

    /// <summary>It stays open, and can only be answered the way it was answered already.</summary>
    [Fact]
    public async Task A_request_waits_for_the_provider_and_cannot_be_taken_back_meanwhile()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");
        var request = await AskForItBackAsync(buyer, payment, 4m);
        Factory.Provider.AnswersNextRefund(payment, PaymentGatewayResult.Unavailable("No answer."));

        await ShouldBeAsync(
            await DecideAsync(staff, request, approve: true),
            HttpStatusCode.ServiceUnavailable,
            FinancialErrorCodes.RefundUnanswered);
        await ShouldBeAsync(
            await DecideAsync(staff, request, approve: false),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.RefundUnderWay);
        await ShouldBeAsync(
            await buyer.PostAsync($"{Financial}/refund-requests/{request}/withdraw", new { }),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.RefundUnderWay);
        (await RequestAsync(buyer, request)).Status.Should().Be("Requested");

        (await DecideAsync(staff, request, approve: true)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(400, 400);
        (await BookedAsync(buyer)).Should().Equal(400);
        (await RequestAsync(buyer, request)).Status.Should().Be("Approved");
    }

    [Fact]
    public async Task A_request_the_provider_has_answered_meanwhile_is_agreed_to_without_asking_again()
    {
        var staff = await StaffAsync("Admin");
        var (buyer, payment) = await PaidAsync(15m);
        var request = await AskForItBackAsync(buyer, payment, 4m);
        await LeftUnansweredAsync(payment, () => DecideAsync(staff, request, approve: true));
        await ProviderGaveBackAsync(payment, 400);

        (await DecideAsync(staff, request, approve: true)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(400);
        (await BookedAsync(buyer)).Should().Equal(400);
        var (status, refund) = await RequestAsync(buyer, request);
        status.Should().Be("Approved");
        refund.Should().NotBeNull();
    }

    /// <summary>A refusal is an answer. The next try is another refund, with a key of its own.</summary>
    [Fact]
    public async Task A_refund_the_provider_refuses_leaves_the_request_open_for_another_try()
    {
        var (buyer, payment) = await PaidAsync(15m);
        var staff = await StaffAsync("Admin");
        var request = await AskForItBackAsync(buyer, payment, 4m);
        Factory.Provider.AnswersNextRefund(payment, PaymentGatewayResult.Declined("no_balance", "Not enough money."));

        await ShouldBeAsync(
            await DecideAsync(staff, request, approve: true),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.RefundNotAllowed,
            "Not enough money.");
        (await RequestAsync(buyer, request)).Should().Be(("Requested", null));
        (await RefundStatesAsync(buyer, payment)).Should().Equal("Failed");
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 0, 1_500));

        (await DecideAsync(staff, request, approve: true)).StatusCode.Should().Be(HttpStatusCode.OK);

        Factory.Provider.RefundsOf(payment).Select(asked => asked.IdempotencyKey).Should().OnlyHaveUniqueItems();
        (await BookedAsync(buyer)).Should().Equal(400);
    }

    /// <summary>What was paid for is gone once all of the money is back, and not before.</summary>
    [Fact]
    public async Task A_promotion_ends_when_all_of_its_money_is_back()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var bought = await BuyAndPayAsync(seller, bicycle);
        var staff = await StaffAsync("Admin");
        Factory.Provider.AnswersNextRefund(bought.Payment, PaymentGatewayResult.Unavailable("No answer."));

        await RefundAsync(staff, bought.Payment, null);
        (await StatusesAsync(seller, bought)).Should().Equal("Active");

        await RefundAsync(staff, bought.Payment, null);
        (await StatusesAsync(seller, bought)).Should().Equal("Refunded");
    }

    // ── Taking the money ─────────────────────────────────────────────────────────────────────

    /// <summary>What was bought is handed over whole, so it is paid for whole.</summary>
    [Fact]
    public async Task A_purchase_is_not_taken_in_part()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var bought = await BuyAsync(seller, bicycle);
        await seller.PostAsync($"{Financial}/payment-intents/{bought.Payment}/authorize", new { });

        var refused = await CaptureAsync(seller, bought.Payment, 0.5m);

        await ShouldBeAsync(refused, HttpStatusCode.Conflict, FinancialErrorCodes.PaymentTakenInFull);
        Factory.Provider.CapturesOf(bought.Payment).Should().BeEmpty();
        (await StatusesAsync(seller, bought)).Should().Equal("Scheduled");

        (await CaptureAsync(seller, bought.Payment, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusesAsync(seller, bought)).Should().Equal("Active");
    }

    /// <summary>It is worth as much as arrives, and that much is asked for.</summary>
    [Fact]
    public async Task A_deposit_can_be_taken_in_part_and_that_part_given_back()
    {
        var buyer = await BuyerAsync();
        var payment = (await DataAsync(await buyer.PostAsync($"{Financial}/wallets/me/deposits", new
        {
            amount = 25m,
            currency = "USD",
            methodKind = "Card",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }))).GetProperty("paymentIntentId").GetGuid();
        await buyer.PostAsync($"{Financial}/payment-intents/{payment}/authorize", new { });

        (await CaptureAsync(buyer, payment, 10m)).StatusCode.Should().Be(HttpStatusCode.OK);

        Factory.Provider.CapturesOf(payment).Should().ContainSingle().Which.Amount.MinorUnits.Should().Be(1_000);
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 0, 1_000));

        (await RefundAsync(await StaffAsync("Admin"), payment, null)).StatusCode.Should().Be(HttpStatusCode.OK);

        Asked(payment).Should().Equal(1_000);
        (await PaymentAsync(buyer, payment)).Should().Be(("Refunded", 1_000, 0));
    }

    /// <summary>A provider refuses the second time, and a payment that was taken would read as one that failed.</summary>
    [Fact]
    public async Task A_payment_that_was_taken_is_not_taken_again()
    {
        var (buyer, payment) = await PaidAsync(15m);
        Factory.Provider.Has(payment, MoneyAtProvider.Lapsed);

        await ShouldBeAsync(
            await CaptureAsync(buyer, payment, null),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.PaymentTransitionInvalid);

        Factory.Provider.CapturesOf(payment).Should().HaveCount(1);
        (await PaymentAsync(buyer, payment)).Should().Be(("Captured", 0, 1_500));
    }

    // ── What people do ───────────────────────────────────────────────────────────────────────

    /// <summary>Somebody who has paid for something, and the payment.</summary>
    private async Task<(ListingPerson Buyer, Guid Payment)> PaidAsync(decimal amount)
    {
        var buyer = await BuyerAsync();
        var payment = (await DataAsync(await buyer.PostAsync($"{Financial}/payment-intents", new
        {
            amount,
            currency = "USD",
            methodKind = "Card",
            description = "Something that was paid for"
        }))).GetProperty("paymentIntentId").GetGuid();

        (await ProviderTellsAsync(payment, "authorized", (long)(amount * 100), total: false, eventId: null))
            .Should().Be((HttpStatusCode.OK, "Applied"));

        return (buyer, payment);
    }

    private static Task<HttpResponseMessage> CaptureAsync(ListingPerson buyer, Guid payment, decimal? amount) =>
        buyer.PostAsync($"{Financial}/payment-intents/{payment}/capture", new { amount });

    private static Task<HttpResponseMessage> RefundAsync(ListingPerson staff, Guid payment, decimal? amount) =>
        staff.PostAsync($"{Financial}/payment-intents/{payment}/refunds", new { amount, reason = "Goodwill" });

    /// <summary>An hour ago the provider was asked for some of a payment back, and it never answered.</summary>
    private async Task LeftUnansweredAsync(Guid payment, Func<Task<HttpResponseMessage>> refund)
    {
        Factory.Provider.AnswersNextRefund(payment, PaymentGatewayResult.Unavailable("No answer."));

        await ShouldBeAsync(
            await AgoAsync(AnHour, refund), HttpStatusCode.ServiceUnavailable, FinancialErrorCodes.RefundUnanswered);
    }

    private static async Task<Guid> AskForItBackAsync(ListingPerson buyer, Guid payment, decimal amount) =>
        (await DataAsync(await buyer.PostAsync(
            $"{Financial}/payment-intents/{payment}/refund-requests",
            new { amount, reason = "NotDelivered", note = "Part of it never came." })))
        .GetProperty("refundRequestId").GetGuid();

    private static Task<HttpResponseMessage> DecideAsync(ListingPerson staff, Guid request, bool approve) =>
        staff.PostAsync(
            $"{Financial}/operations/refund-requests/{request}/decide",
            new { approve, decisionNote = "We have looked into it with the seller." });

    /// <summary>The provider tells how much of a payment it has given back so far.</summary>
    private Task<(HttpStatusCode Status, string? Outcome)> ProviderGaveBackAsync(
        Guid payment, long soFar, string? eventId = null) =>
        ProviderTellsAsync(payment, "refunded", soFar, total: true, eventId);

    private async Task<(HttpStatusCode Status, string? Outcome)> ProviderTellsAsync(
        Guid payment, string what, long minorUnits, bool total, string? eventId)
    {
        var body = JsonSerializer.Serialize(new
        {
            eventKind = what,
            externalReference = payment.ToString(),
            eventId = eventId ?? Guid.NewGuid().ToString("N"),
            amountMinorUnits = minorUnits,
            amountIsTotalSoFar = total,
            currency = "USD"
        });

        using var provider = Factory.CreateClient();
        using var report = new HttpRequestMessage(
            HttpMethod.Post, $"{Financial}/webhooks/{SimulatedPaymentGateway.ProviderName}")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };

        report.Headers.Add(SimulatedPaymentWebhookProcessor.SignatureHeader, SimulatedPaymentWebhookProcessor.Sign(body));

        var response = await provider.SendAsync(report);

        return (
            response.StatusCode,
            response.IsSuccessStatusCode ? (await DataAsync(response)).GetProperty("outcome").GetString() : null);
    }

    // ── What is written down ─────────────────────────────────────────────────────────────────

    /// <summary>The sums the provider was asked to give back, in cents.</summary>
    private IEnumerable<long> Asked(Guid payment) =>
        Factory.Provider.RefundsOf(payment).Select(request => request.Amount.MinorUnits);

    /// <summary>The refunds in the books for somebody who paid, in cents.</summary>
    private Task<List<long>> BookedAsync(ListingPerson buyer) =>
        Factory.ReadAsync(async db => (await db.Set<FinancialTransaction>().AsNoTracking()
                .Where(row => row.InitiatedByUserId == buyer.Id && row.TransactionType == TransactionType.Refund)
                .ToListAsync())
            .OrderBy(row => row.OccurredAt)
            .Select(row => row.Amount.MinorUnits)
            .ToList());

    private static async Task<(string? Status, long Refunded, long Left)> PaymentAsync(ListingPerson buyer, Guid payment)
    {
        var read = await buyer.GetAsync($"{Financial}/payment-intents/{payment}");

        return (
            read.GetProperty("status").GetString(),
            read.GetProperty("refunded").GetProperty("minorUnits").GetInt64(),
            read.GetProperty("refundableRemaining").GetProperty("minorUnits").GetInt64());
    }

    private static async Task<List<string?>> RefundStatesAsync(ListingPerson buyer, Guid payment) =>
    [
        .. (await buyer.GetAsync($"{Financial}/payment-intents/{payment}")).GetProperty("refunds").EnumerateArray()
            .Select(refund => refund.GetProperty("status").GetString())
    ];

    private static async Task<(string? Status, string? Refund)> RequestAsync(ListingPerson buyer, Guid request)
    {
        var read = (await buyer.GetAsync($"{Financial}/refund-requests/me")).EnumerateArray()
            .Single(row => row.GetProperty("refundRequestId").GetGuid() == request);

        return (
            read.GetProperty("status").GetString(),
            read.TryGetProperty("refundId", out var refund) ? refund.GetString() : null);
    }

    private static async Task ShouldBeAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string? says = null)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);
        JsonDocument.Parse(body).RootElement.GetProperty("code").GetString().Should().Be(code);

        if (says is not null)
        {
            body.Should().Contain(says.ToString(CultureInfo.InvariantCulture));
        }
    }
}
