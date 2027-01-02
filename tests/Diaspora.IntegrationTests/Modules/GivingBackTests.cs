using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Money that goes back from one member to another, over real HTTP (owner, 1 Jan 2027): whoever was paid gives it back
/// when they like, whoever paid can ask for it, and staff decide when the two do not agree. Only what is still in the
/// wallet can be taken out of it.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class GivingBackTests : DirectPaymentTestBase
{
    private const string SoldTwice = "I had sold it to somebody else, sorry.";

    private const string StaffNote = "The photos show another bicycle than the one that was sold.";

    public GivingBackTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Whoever was paid ─────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_seller_gives_all_of_it_back()
    {
        var (buyer, seller, payment) = await PaidAsync();

        var answer = await DataAsync(await GiveBackAsync(seller, payment, note: SoldTwice));

        answer.GetProperty("status").GetString().Should().Be("Refunded");
        (await BalanceAsync(buyer)).Should().Be(7_500m);
        (await BalanceAsync(seller)).Should().Be(0m);
        (await StandingAsync(buyer, payment)).Should().Be(("Refunded", 7_500m, 0m));

        var back = (await buyer.GetAsync($"{Direct}/{payment}")).GetProperty("payment").GetProperty("refunds")
            .EnumerateArray().Should().ContainSingle().Subject;
        back.GetProperty("reason").GetString().Should().Be("GivenBack");
        back.GetProperty("note").GetString().Should().Be(SoldTwice);

        (await LinesOfAsync(buyer)).Where(line => line.EntryType == LedgerEntryType.Refund).Should().HaveCount(2)
            .And.OnlyContain(line => line.AmountMinorUnits == 750_000, "the two wallets, and no other");
        foreach (var person in new[] { buyer, seller })
        {
            (await person.GetAsync($"{Financial}/wallets/me/transactions")).EnumerateArray()
                .Select(line => line.GetProperty("transactionType").GetString()).First()
                .Should().Be("DirectPaymentRefund", "a refund from Diaspora has another name in the history");
        }

        (await HeardAsync(buyer)).Should().Equal("You paid 7,500.00 MUR", "7,500.00 MUR is back in your wallet");
        (await HeardAsync(seller)).Should().Equal(["You were paid 7,500.00 MUR"], "they know what they did themselves");
    }

    [Fact]
    public async Task Parts_of_it_go_back_until_nothing_is_left()
    {
        var (buyer, seller, payment) = await PaidAsync();

        await DataAsync(await GiveBackAsync(seller, payment, 2_000m));
        (await StandingAsync(buyer, payment)).Should().Be(("Captured", 2_000m, 5_500m));

        await ShouldBeRefusedAsync(
            await GiveBackAsync(seller, payment, 5_500.01m), HttpStatusCode.Conflict, FinancialErrorCodes.RefundExceedsCaptured);

        await DataAsync(await GiveBackAsync(seller, payment));
        await ShouldBeRefusedAsync(
            await GiveBackAsync(seller, payment), HttpStatusCode.Conflict, FinancialErrorCodes.RefundExceedsCaptured);

        (await BalanceAsync(buyer)).Should().Be(7_500m);
        (await HeardAsync(buyer)).Should().Equal(
            "You paid 7,500.00 MUR", "2,000.00 MUR is back in your wallet", "5,500.00 MUR is back in your wallet");
    }

    [Fact]
    public async Task The_same_key_gives_back_once()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var key = Guid.NewGuid();

        await DataAsync(await GiveBackAsync(seller, payment, 2_000m, key));
        await DataAsync(await GiveBackAsync(seller, payment, 2_000m, key));

        (await BalanceAsync(buyer)).Should().Be(2_000m);
        (await StandingAsync(buyer, payment)).Refunded.Should().Be(2_000m);
    }

    [Fact]
    public async Task Nobody_else_gives_it_back()
    {
        var (buyer, seller, payment) = await PaidAsync();

        foreach (var person in new[] { buyer, await BuyerAsync(), await StaffAsync("Admin") })
        {
            await ShouldBeRefusedAsync(
                await GiveBackAsync(person, payment), HttpStatusCode.NotFound, FinancialErrorCodes.PaymentIntentNotFound);
        }

        (await BalanceAsync(seller)).Should().Be(7_500m);
    }

    /// <summary>A refusal leaves nothing behind, so the same payment goes back once there is enough again.</summary>
    [Fact]
    public async Task What_the_seller_has_spent_waits_until_they_have_it_again()
    {
        var (buyer, seller, payment) = await PaidAsync();
        await SpendAsync(seller, 5_000m);

        await ShouldBeRefusedAsync(
            await GiveBackAsync(seller, payment), HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);
        (await BalanceAsync(seller)).Should().Be(2_500m);
        (await StandingAsync(buyer, payment)).Should().Be(("Captured", 0m, 7_500m));

        await FillWalletAsync(seller, 5_000m);
        await DataAsync(await GiveBackAsync(seller, payment));

        (await BalanceAsync(buyer)).Should().Be(7_500m);
        (await BalanceAsync(seller)).Should().Be(0m);
    }

    // ── Whoever paid asks ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Giving_back_answers_a_request_and_staff_have_nothing_left_to_decide()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);

        (await HeardAsync(seller)).Should().Equal(
            "You were paid 7,500.00 MUR", "Somebody asks for 7,500.00 MUR back");
        (await seller.GetAsync($"{Direct}/{payment}")).GetProperty("refundRequest").GetProperty("status").GetString()
            .Should().Be("Requested");

        await DataAsync(await GiveBackAsync(seller, payment, note: SoldTwice));

        (await Factory.RefundsAskedForAsync(payment)).Should().BeEmpty();
        (await RequestAsync(buyer, request)).GetProperty("status").GetString().Should().Be("Approved");
        (await HeardAsync(buyer)).Should().Equal(
            ["You paid 7,500.00 MUR", "7,500.00 MUR is back in your wallet"], "Diaspora decided nothing");
        await ShouldBeRefusedAsync(
            await DecideAsync(await StaffAsync("Admin"), request, approve: true),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.RefundRequestNotDecidable);
        (await BalanceAsync(buyer)).Should().Be(7_500m);
    }

    /// <summary>They asked for more, so the rest is still to be decided.</summary>
    [Fact]
    public async Task Less_than_was_asked_for_leaves_the_request_open()
    {
        var (buyer, seller, payment) = await PaidAsync();
        await AskAsync(buyer, payment, 5_000m);

        await DataAsync(await GiveBackAsync(seller, payment, 4_999m));
        (await Factory.RefundsAskedForAsync(payment)).Should().ContainSingle();

        await DataAsync(await GiveBackAsync(seller, payment));
        (await Factory.RefundsAskedForAsync(payment)).Should().BeEmpty("nothing is left that could go back");
    }

    // ── Staff ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Staff_have_it_given_back()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);

        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve: true));

        (await BalanceAsync(buyer)).Should().Be(7_500m);
        (await BalanceAsync(seller)).Should().Be(0m);
        (await HeardAsync(seller)).Should().Equal(
            "You were paid 7,500.00 MUR",
            "Somebody asks for 7,500.00 MUR back",
            "7,500.00 MUR was taken out of your wallet");
        (await BodiesAsync(buyer)).Should().Contain(body => body.Contains("The money is back in your wallet."))
            .And.NotContain(body => body.Contains("on its way"));
    }

    [Fact]
    public async Task Staff_take_back_what_is_still_in_the_wallet_and_no_more()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);
        await SpendAsync(seller, 5_000m);

        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve: true));

        (await BalanceAsync(buyer)).Should().Be(2_500m);
        (await BalanceAsync(seller)).Should().Be(0m);
        (await StandingAsync(buyer, payment)).Should().Be(("Captured", 2_500m, 5_000m));
        await Factory.DrainOutboxAsync();
        (await BodiesAsync(buyer)).Should().Contain(body => body.Contains(
            "2,500.00 MUR is back in your wallet. There was no more left in the wallet that you had paid it into."));
    }

    [Fact]
    public async Task An_empty_wallet_leaves_the_request_to_be_decided()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);
        var staff = await StaffAsync("Admin");
        await SpendAsync(seller, 7_500m);

        await ShouldBeRefusedAsync(
            await DecideAsync(staff, request, approve: true), HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);
        (await Factory.RefundsAskedForAsync(payment)).Should().ContainSingle();

        await FillWalletAsync(seller, 7_500m);
        await DataAsync(await DecideAsync(staff, request, approve: true));
        (await BalanceAsync(buyer)).Should().Be(7_500m);
    }

    [Fact]
    public async Task Whoever_was_paid_hears_that_they_keep_it()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);

        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve: false));

        (await HeardAsync(seller)).Should().Equal(
            "You were paid 7,500.00 MUR", "Somebody asks for 7,500.00 MUR back", "You keep the 7,500.00 MUR");
        (await HeardAsync(buyer)).Should().Equal("You paid 7,500.00 MUR", "Your refund request was turned down");
        (await BalanceAsync(seller)).Should().Be(7_500m);
    }

    /// <summary>Staff write to whoever asked. What they say about the other member is not for that member to read here.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_staff_wrote_is_read_by_whoever_asked(bool approve)
    {
        var (buyer, seller, payment) = await PaidAsync();
        var request = await AskAsync(buyer, payment);
        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve));
        await Factory.DrainOutboxAsync();

        (await buyer.GetAsync($"{Direct}/{payment}")).GetRawText().Should().Contain(StaffNote);

        foreach (var path in new[] { $"{Direct}/{payment}", $"{Direct}/received", $"{Financial}/payment-intents/{payment}" })
        {
            (await seller.GetAsync(path)).GetRawText().Should().NotContain(StaffNote);
        }

        (await BodiesAsync(seller)).Should().NotContain(body => body.Contains(StaffNote.TrimEnd('.')));
        JsonSerializer.Serialize(await Factory.ExportModuleAsync("Financial", seller.Id)).Should().NotContain(StaffNote);
    }

    /// <summary>Staff buy and sell as well, and do not decide about their own money.</summary>
    [Fact]
    public async Task Staff_do_not_decide_about_a_payment_of_their_own()
    {
        var (seller, item) = await SellerWithItemAsync();
        var staff = await StaffAsync("Admin");
        await FillWalletAsync(staff, Price);
        var payment = await PaidForAsync(staff, Item, item, Price);
        var request = await AskAsync(staff, payment);

        await ShouldBeRefusedAsync(
            await DecideAsync(staff, request, approve: true), HttpStatusCode.Forbidden, FinancialErrorCodes.RefundOfOwnPayment);
        await ShouldBeRefusedAsync(
            await RefundAsync(staff, payment, "Goodwill"), HttpStatusCode.Forbidden, FinancialErrorCodes.RefundOfOwnPayment);

        (await BalanceAsync(seller)).Should().Be(7_500m);
        await DataAsync(await DecideAsync(await StaffAsync("Admin"), request, approve: true));
        (await BalanceAsync(staff)).Should().Be(7_500m);
    }

    [Fact]
    public async Task Only_whoever_was_paid_can_say_that_they_gave_it_back()
    {
        var (buyer, _, payment) = await PaidAsync();

        await ShouldBeRefusedAsync(
            await RefundAsync(await StaffAsync("Admin"), payment, "GivenBack"),
            HttpStatusCode.BadRequest,
            FinancialErrorCodes.RefundNotAllowed);
        (await buyer.PostAsync(
                $"{Financial}/payment-intents/{payment}/refund-requests", new { reason = "GivenBack", note = "They did." }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    // ── Leaving ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Without an account there is no wallet to take the money from.</summary>
    [Fact]
    public async Task Nobody_leaves_while_somebody_waits_for_their_money()
    {
        var (buyer, seller, payment) = await PaidAsync();
        await AskAsync(buyer, payment);
        await SpendAsync(seller, 7_500m);

        (await BlockersAsync(seller)).Should().Equal(
            "Somebody who paid you asks for 7,500.00 MUR back. Give it back, or wait until Diaspora has decided.");

        await FillWalletAsync(seller, 7_500m);
        await DataAsync(await GiveBackAsync(seller, payment));
        (await BlockersAsync(seller)).Should().BeEmpty();
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> AskAsync(ListingPerson buyer, Guid payment, decimal? amount = null) =>
        (await DataAsync(await buyer.PostAsync(
            $"{Financial}/payment-intents/{payment}/refund-requests",
            new { amount, reason = "NotDelivered", note = "Nobody was at the door." })))
        .GetProperty("refundRequestId").GetGuid();

    private static Task<HttpResponseMessage> DecideAsync(ListingPerson staff, Guid request, bool approve) =>
        staff.PostAsync(
            $"{Financial}/operations/refund-requests/{request}/decide", new { approve, decisionNote = StaffNote });

    private static Task<HttpResponseMessage> RefundAsync(ListingPerson staff, Guid payment, string reason) =>
        staff.PostAsync($"{Financial}/payment-intents/{payment}/refunds", new { reason });

    private static async Task<JsonElement> RequestAsync(ListingPerson buyer, Guid request) =>
        (await buyer.GetAsync($"{Financial}/refund-requests/me")).EnumerateArray()
            .Single(row => row.GetProperty("refundRequestId").GetGuid() == request);

    private async Task<List<string>> BodiesAsync(ListingPerson person)
    {
        await Factory.DrainOutboxAsync();

        return [.. (await Factory.NoticesAsync(person.Id)).Select(notice => notice.Body)];
    }

    private static async Task<List<string?>> BlockersAsync(ListingPerson person) =>
    [
        .. (await person.GetAsync("/api/v1/privacy/deletion/preview")).GetProperty("blockers").EnumerateArray()
            .Where(blocker => blocker.GetProperty("module").GetString() == "Financial")
            .Select(blocker => blocker.GetProperty("description").GetString())
    ];
}
