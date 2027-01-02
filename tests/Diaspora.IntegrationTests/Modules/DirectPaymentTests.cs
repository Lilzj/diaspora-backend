using System.Net;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Options;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;
using MarketplaceListingId = Diaspora.SharedKernel.Identity.MarketplaceListingId;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Paying another member, over real HTTP (1 Jan 2027): the money goes from one wallet straight into the other, what was
/// paid for is handed over in the same step, and a payment that is refused changes nothing.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class DirectPaymentTests : DirectPaymentTestBase
{
    public DirectPaymentTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Something for sale ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_the_buyer_pays_is_what_the_seller_gets()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);

        var paid = await DataAsync(await PayForAsync(buyer, Item, item, Price));

        paid.GetProperty("status").GetString().Should().Be("Captured");
        paid.GetProperty("purpose").GetString().Should().Be("DirectPayment");
        paid.GetProperty("description").GetString().Should().Be("Bicycle");
        paid.GetProperty("payerUserId").GetGuid().Should().Be(buyer.Id);
        paid.GetProperty("payeeUserId").GetGuid().Should().Be(seller.Id);
        (await BalanceAsync(buyer)).Should().Be(2_500m);
        (await BalanceAsync(seller)).Should().Be(7_500m);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Sold);

        (await LinesOfAsync(buyer)).Select(line => (line.Direction, line.AmountMinorUnits, line.EntryType))
            .Should().BeEquivalentTo(
            [
                (LedgerDirection.Debit, 750_000L, LedgerEntryType.DirectPayment),
                (LedgerDirection.Credit, 750_000L, LedgerEntryType.DirectPayment)
            ], "none of it goes to Diaspora");
    }

    /// <summary>Somebody who sells for the first time has no wallet, or has one for another currency.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("GBP")]
    public async Task The_first_sale_opens_the_wallet_it_is_paid_into(string? earlier)
    {
        var (seller, item) = await SellerWithItemAsync();
        await OnlyHasWalletInAsync(seller, earlier);
        var buyer = await WithMoneyAsync(Price);

        await PaidForAsync(buyer, Item, item, Price);

        (await BalanceAsync(seller)).Should().Be(Price);
        (await BalanceAsync(buyer)).Should().Be(0m);
    }

    [Fact]
    public async Task One_payment_buys_one_of_several()
    {
        var (seller, item) = await SellerWithItemAsync(quantity: 2);
        var (first, second, third) = (await WithMoneyAsync(Price), await WithMoneyAsync(Price), await WithMoneyAsync(Price));

        await PaidForAsync(first, Item, item, Price);
        (await StatusOfAsync(item)).Should().NotBe(ListingStatus.Sold, "there is one left");

        await PaidForAsync(second, Item, item, Price);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Sold);

        await ShouldBeRefusedAsync(
            await PayForAsync(third, Item, item, Price), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentSubjectOver);

        (await BalanceAsync(third)).Should().Be(Price);
        (await BalanceAsync(seller)).Should().Be(15_000m);
    }

    /// <summary>A phone that got no answer asks again with the same key.</summary>
    [Fact]
    public async Task A_payment_that_is_sent_twice_is_made_once()
    {
        var (seller, item) = await SellerWithItemAsync(quantity: 2);
        var buyer = await WithMoneyAsync(20_000m);
        var key = Guid.NewGuid();

        var first = await DataAsync(await PayForAsync(buyer, Item, item, Price, key));
        var again = await DataAsync(await PayForAsync(buyer, Item, item, Price, key));

        again.GetProperty("paymentIntentId").GetGuid().Should().Be(first.GetProperty("paymentIntentId").GetGuid());
        (await BalanceAsync(buyer)).Should().Be(12_500m);
        (await BalanceAsync(seller)).Should().Be(7_500m);

        var (_, other) = await SellerWithItemAsync();
        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, other, Price, key),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentKeyReused);
        (await BalanceAsync(buyer)).Should().Be(12_500m);
    }

    [Theory]
    [InlineData(7_000, "MUR")]
    [InlineData(7_500.01, "MUR")]
    [InlineData(7_500, "USD")]
    public async Task Nobody_pays_another_price_than_the_one_they_were_shown(decimal shown, string currency)
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, shown, currency: currency),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentPriceChanged);

        await NothingMovedAsync(buyer, 10_000m, seller, item);
    }

    [Fact]
    public async Task Without_enough_in_the_wallet_nothing_changes_and_the_same_key_pays_later()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(7_499.99m);
        var key = Guid.NewGuid();

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price, key), HttpStatusCode.Conflict, FinancialErrorCodes.InsufficientFunds);

        await NothingMovedAsync(buyer, 7_499.99m, seller, item);

        await FillWalletAsync(buyer, 0.01m);
        await DataAsync(await PayForAsync(buyer, Item, item, Price, key));

        (await BalanceAsync(buyer)).Should().Be(0m);
        (await BalanceAsync(seller)).Should().Be(7_500m);
    }

    [Fact]
    public async Task Nobody_pays_themselves()
    {
        var (seller, item) = await SellerWithItemAsync();
        await FillWalletAsync(seller, 10_000m);

        await ShouldBeRefusedAsync(
            await PayForAsync(seller, Item, item, Price), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentOwnSubject);

        (await StatusOfAsync(item)).Should().Be(ListingStatus.Active);
    }

    /// <summary>
    /// The sum on a swap is what is added to the thing that is swapped, an auction ends with a bid, and a buying request
    /// says what somebody would pay themselves.
    /// </summary>
    [Theory]
    [InlineData(ListingType.Swap)]
    [InlineData(ListingType.Auction)]
    [InlineData(ListingType.Wanted)]
    [InlineData(ListingType.Giveaway)]
    public async Task A_sum_that_is_no_price_is_not_paid(ListingType type)
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        await Factory.ChangeAsync(async db => await db.Set<MarketplaceListing>()
            .Where(listing => listing.Id == MarketplaceListingId.From(item))
            .ExecuteUpdateAsync(row => row.SetProperty(listing => listing.ListingType, type)));

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentNoPrice);

        await NothingMovedAsync(buyer, 10_000m, seller, item);
    }

    [Fact]
    public async Task What_a_member_cannot_see_they_cannot_pay_for()
    {
        var seller = await BuyerAsync();
        await seller.SellerAsync("Amara");
        var draft = await seller.ItemAsync("Bicycle", publish: false);
        var (_, hidden) = await LandlordWithHomeAsync();
        await Factory.ChangeAsync(async db =>
            (await db.Set<HousingListing>().SingleAsync(home => home.Id == HousingListingId.From(hidden)))
            .Hide("Somebody looks into it.", moderatorId: null, DateTimeOffset.UtcNow));
        var buyer = await WithMoneyAsync(10_000m);

        foreach (var (kind, what) in new[] { (Item, draft), (Home, hidden), (Item, Guid.NewGuid()) })
        {
            await ShouldBeRefusedAsync(
                await PayForAsync(buyer, kind, what, Price),
                HttpStatusCode.NotFound,
                FinancialErrorCodes.DirectPaymentSubjectNotFound);
        }

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, "Advertisement", draft, Price),
            HttpStatusCode.BadRequest,
            FinancialErrorCodes.SubjectInvalid);
    }

    /// <summary>An item that sells ends the chats about it. Whoever bought it still has to agree on when to collect it.</summary>
    [Fact]
    public async Task The_buyer_can_still_write_to_the_seller()
    {
        var (seller, item) = await SellerWithItemAsync();
        var (buyer, other) = (await WithMoneyAsync(Price), await BuyerAsync());
        var (theirs, others) = (await OpenChatAsync(buyer, item), await OpenChatAsync(other, item));

        await PaidForAsync(buyer, Item, item, Price);
        await Factory.DrainOutboxAsync();

        (await WriteAsync(buyer, theirs)).IsSuccessStatusCode.Should().BeTrue();
        (await WriteAsync(seller, theirs)).IsSuccessStatusCode.Should().BeTrue();
        (await WriteAsync(other, others)).IsSuccessStatusCode.Should().BeFalse("it is sold");
    }

    // ── The deposit for a home ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task One_member_pays_the_deposit_for_a_home_once()
    {
        var (landlord, home) = await LandlordWithHomeAsync();
        var (tenant, other) = (await WithMoneyAsync(20_000m), await WithMoneyAsync(20_000m));

        var paid = await DataAsync(await PayForAsync(tenant, Home, home, 9_000m));

        paid.GetProperty("description").GetString().Should().Be("Deposit for Two rooms");
        (await BalanceAsync(landlord)).Should().Be(9_000m);

        await ShouldBeRefusedAsync(
            await PayForAsync(tenant, Home, home, 9_000m), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentAlreadyPaid);
        await ShouldBeRefusedAsync(
            await PayForAsync(other, Home, home, 9_000m), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentNoPlacesLeft);

        (await BalanceAsync(tenant)).Should().Be(11_000m);
        (await BalanceAsync(other)).Should().Be(20_000m);
    }

    [Fact]
    public async Task A_home_with_two_units_takes_two_deposits()
    {
        var (landlord, home) = await LandlordWithHomeAsync(units: 2);

        foreach (var tenant in new[] { await WithMoneyAsync(9_000m), await WithMoneyAsync(9_000m) })
        {
            await PaidForAsync(tenant, Home, home, 9_000m);
        }

        await ShouldBeRefusedAsync(
            await PayForAsync(await WithMoneyAsync(9_000m), Home, home, 9_000m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentNoPlacesLeft);
        (await BalanceAsync(landlord)).Should().Be(18_000m);
    }

    [Fact]
    public async Task A_deposit_that_went_back_makes_room_for_the_next()
    {
        var (landlord, home) = await LandlordWithHomeAsync();
        var (tenant, next) = (await WithMoneyAsync(9_000m), await WithMoneyAsync(9_000m));
        var payment = await PaidForAsync(tenant, Home, home, 9_000m);

        await DataAsync(await GiveBackAsync(landlord, payment, 4_000m));
        await ShouldBeRefusedAsync(
            await PayForAsync(next, Home, home, 9_000m), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentNoPlacesLeft);

        await DataAsync(await GiveBackAsync(landlord, payment));
        await PaidForAsync(next, Home, home, 9_000m);

        (await BalanceAsync(tenant)).Should().Be(9_000m);
        (await BalanceAsync(landlord)).Should().Be(9_000m);
    }

    /// <summary>Somebody lived there, moved out, and the home is offered again. Their deposit is not for this time.</summary>
    [Fact]
    public async Task A_home_that_is_offered_again_takes_a_deposit_again()
    {
        var (_, home) = await LandlordWithHomeAsync();
        await PaidForAsync(await WithMoneyAsync(9_000m), Home, home, 9_000m);
        await Factory.ChangeAsync(async db => await db.Set<PaymentIntent>()
            .Where(payment => payment.SubjectId == home)
            .ExecuteUpdateAsync(row => row
                .SetProperty(payment => payment.CreatedAt, DateTimeOffset.UtcNow.AddDays(-400))));

        await PaidForAsync(await WithMoneyAsync(9_000m), Home, home, 9_000m);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task A_home_without_a_deposit_has_nothing_to_pay(int? deposit)
    {
        var (_, home) = await LandlordWithHomeAsync(deposit);

        await ShouldBeRefusedAsync(
            await PayForAsync(await WithMoneyAsync(20_000m), Home, home, 15_000m),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentNoPrice);
    }

    // ── Who can pay whom ─────────────────────────────────────────────────────────────────────

    /// <summary>A frozen wallet still takes money in, and its owner could not get at it.</summary>
    [Fact]
    public async Task Nobody_pays_into_or_from_a_frozen_wallet()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        await FillWalletAsync(seller, 1m);

        await FreezeAsync(seller, frozen: true);
        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentPayeeUnavailable);
        (await QuoteAsync(buyer, Item, item)).GetProperty("canPay").GetBoolean().Should().BeFalse();

        await FreezeAsync(seller, frozen: false);
        await FreezeAsync(buyer, frozen: true);
        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price), HttpStatusCode.Conflict, FinancialErrorCodes.WalletFrozen);

        (await BalanceAsync(buyer)).Should().Be(10_000m);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Active);
    }

    [Fact]
    public async Task Nothing_is_paid_for_what_somebody_else_bought_in_the_meantime()
    {
        var seller = await BuyerAsync();
        await FillWalletAsync(seller, 1m);
        var buyer = await WithMoneyAsync(10_000m);
        Factory.SoldMeanwhile.Seller = seller.Id;

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, SoldMeanwhileSource.Kind, Guid.NewGuid(), Price),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentSubjectOver);

        (await BalanceAsync(buyer)).Should().Be(10_000m);
        (await BalanceAsync(seller)).Should().Be(1m);
        (await Factory.ReadAsync(db => db.Set<PaymentIntent>().CountAsync(payment => payment.PayerUserId == buyer.Id)))
            .Should().Be(0);
    }

    [Fact]
    public async Task Nobody_pays_a_seller_whom_staff_have_suspended()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        var owner = UserId.From(seller.Id);
        await Factory.ChangeAsync(async db =>
            (await db.Set<SellerProfile>().SingleAsync(profile => profile.OwnerUserId == owner))
            .Suspend("Somebody looks into it.", UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentNotNow);

        (await BalanceAsync(buyer)).Should().Be(10_000m);
    }

    [Fact]
    public async Task Nobody_pays_while_staff_have_restricted_their_money()
    {
        var (_, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        await Factory.ChangeAsync(async db =>
            (await db.Set<FinancialAccount>().SingleAsync(account =>
                account.OwnerId == buyer.Id && account.AccountType == FinancialAccountType.Personal))
            .Restrict("Somebody looks into it.", DateTimeOffset.UtcNow));

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price), HttpStatusCode.Forbidden, FinancialErrorCodes.AccountRestricted);

        (await BalanceAsync(buyer)).Should().Be(10_000m);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Active);
    }

    [Fact]
    public async Task A_payment_that_the_fraud_check_refuses_is_not_made()
    {
        var (_, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        Factory.Fraud.Refuse(buyer.Id);

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price), HttpStatusCode.Forbidden, FinancialErrorCodes.FraudRefused);

        (await BalanceAsync(buyer)).Should().Be(10_000m);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Active);
    }

    /// <summary>What they paid Diaspora about the same item is not what they pay for the item.</summary>
    [Fact]
    public async Task The_key_of_a_payment_to_Diaspora_does_not_answer_for_one_to_a_member()
    {
        var (_, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(10_000m);
        var key = Guid.NewGuid();
        await Factory.ChangeAsync(async db =>
        {
            var account = await db.Set<FinancialAccount>().SingleAsync(row =>
                row.OwnerId == buyer.Id && row.AccountType == FinancialAccountType.Personal);

            db.Add(PaymentIntent.Create(
                PaymentIntentId.From(Guid.NewGuid()), buyer.Id, account.Id, Money.FromAmount(Price, "MUR", 2),
                PaymentMethodKind.Wallet, "Bicycle", DateTimeOffset.UtcNow,
                SubjectReference.Create(MonetizationSubjectType.MarketplaceListing, item), key.ToString("N")));
        });

        await ShouldBeRefusedAsync(
            await PayForAsync(buyer, Item, item, Price, key), HttpStatusCode.Conflict, FinancialErrorCodes.DirectPaymentKeyReused);
    }

    [Fact]
    public async Task Whoever_is_not_verified_reads_why_they_cannot_pay()
    {
        var (_, item) = await SellerWithItemAsync();
        var (_, auth) = await RegisterAndVerifyAsync();
        var visitor = Factory.Person(auth);

        var quote = await QuoteAsync(visitor, Item, item);

        quote.GetProperty("canPay").GetBoolean().Should().BeFalse();
        quote.GetProperty("refusalCode").GetString().Should().Be(FinancialErrorCodes.AccountNotEligible);
        quote.GetProperty("refusalMessage").GetString().Should().Be("Verify your account first. Then you can pay here.");
        (await PayForAsync(visitor, Item, item, Price)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Paying_can_be_closed_and_giving_back_stays_open()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var (_, item) = await SellerWithItemAsync();
        await FillWalletAsync(buyer, Price);
        var options = Factory.Services.GetRequiredService<IOptions<FinancialOptions>>().Value;

        try
        {
            options.EnableDirectPayments = false;

            await ShouldBeRefusedAsync(
                await PayForAsync(buyer, Item, item, Price),
                HttpStatusCode.ServiceUnavailable,
                FinancialErrorCodes.DirectPaymentNotNow);
            (await GiveBackAsync(seller, payment)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            options.EnableDirectPayments = true;
        }

        (await BalanceAsync(buyer)).Should().Be(15_000m);
    }

    /// <summary>What a member offers is paid for here, and the other route says so.</summary>
    [Theory]
    [InlineData(Item)]
    [InlineData(Home)]
    public async Task What_members_offer_is_not_paid_for_by_any_other_route(string kind)
    {
        var id = kind == Item ? (await SellerWithItemAsync()).Item : (await LandlordWithHomeAsync()).Home;

        await ShouldBeRefusedAsync(
            await (await WithMoneyAsync(20_000m)).PostAsync($"{Financial}/payment-intents", new
            {
                amount = Price,
                currency = "MUR",
                methodKind = "Wallet",
                description = "Bicycle",
                subjectType = kind,
                subjectId = id,
                idempotencyKey = Guid.NewGuid().ToString("N")
            }),
            HttpStatusCode.Conflict,
            FinancialErrorCodes.DirectPaymentRequired);
    }

    // ── What the page shows ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_page_says_what_it_costs_and_what_is_missing()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(7_000m);

        var before = await QuoteAsync(buyer, Item, item);

        Rupees(before.GetProperty("price")).Should().Be(7_500m);
        Rupees(before.GetProperty("balance")).Should().Be(7_000m);
        Rupees(before.GetProperty("shortfall")).Should().Be(500m);
        before.GetProperty("canPay").GetBoolean().Should().BeTrue("money can be added");
        before.GetProperty("payeeUserId").GetGuid().Should().Be(seller.Id);

        await FillWalletAsync(buyer, 500m);
        (await QuoteAsync(buyer, Item, item)).TryGetProperty("shortfall", out var missing).Should().Be(
            missing.ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task The_page_of_a_home_shows_the_deposit_that_was_paid()
    {
        var (_, home) = await LandlordWithHomeAsync();
        var tenant = await WithMoneyAsync(9_000m);
        var payment = await PaidForAsync(tenant, Home, home, 9_000m);

        var quote = await QuoteAsync(tenant, Home, home);

        quote.GetProperty("canPay").GetBoolean().Should().BeFalse();
        quote.GetProperty("refusalCode").GetString().Should().Be(FinancialErrorCodes.DirectPaymentAlreadyPaid);
        quote.GetProperty("payment").GetProperty("paymentIntentId").GetGuid().Should().Be(payment);
    }

    /// <summary>A page that is only read opens no account and no wallet.</summary>
    [Fact]
    public async Task Looking_at_the_price_opens_no_wallet()
    {
        var (seller, item) = await SellerWithItemAsync();
        var (_, auth) = await RegisterVerifiedMemberAsync();
        var visitor = Factory.Person(auth);
        var before = await WalletsAsync(visitor, seller);

        await QuoteAsync(visitor, Item, item);

        (await WalletsAsync(visitor, seller)).Should().Be(before);
    }

    // ── What both of them find afterwards ────────────────────────────────────────────────────

    [Fact]
    public async Task Both_hear_of_it_and_find_it_in_their_history()
    {
        var (buyer, seller, payment) = await PaidAsync();

        (await HeardAsync(seller)).Should().Equal("You were paid 7,500.00 MUR");
        (await HeardAsync(buyer)).Should().Equal("You paid 7,500.00 MUR");
        (await Factory.NoticesAsync(seller.Id)).Should().Contain(notice => notice.Route == $"/wallet/payments/{payment}");

        foreach (var (person, direction) in new[] { (buyer, "Debit"), (seller, "Credit") })
        {
            var line = (await person.GetAsync($"{Financial}/wallets/me/transactions")).EnumerateArray()
                .Single(row => row.GetProperty("transactionType").GetString() == "DirectPayment");

            line.GetProperty("direction").GetString().Should().Be(direction);
            line.GetProperty("paymentIntentId").GetGuid().Should().Be(payment);
            line.GetProperty("description").GetString().Should().Be("Bicycle");

            var detail = await person.GetAsync($"{Financial}/transactions/{line.GetProperty("transactionId").GetGuid()}");
            detail.GetProperty("transaction").GetProperty("direction").GetString().Should().Be(direction);
            detail.GetProperty("entries").GetArrayLength().Should().Be(1, "the other line is the other member's");
        }
    }

    [Fact]
    public async Task Whoever_was_paid_has_a_list_of_it_and_nobody_else_reads_it()
    {
        var (buyer, seller, payment) = await PaidAsync();
        var stranger = await BuyerAsync();

        (await seller.GetAsync($"{Direct}/received")).EnumerateArray().Should().ContainSingle()
            .Which.GetProperty("payment").GetProperty("paymentIntentId").GetGuid().Should().Be(payment);
        (await buyer.GetAsync($"{Direct}/received")).GetArrayLength().Should().Be(0);

        foreach (var one in new[] { buyer, seller })
        {
            var seen = await one.GetAsync($"{Direct}/{payment}");
            seen.GetProperty("payment").GetProperty("status").GetString().Should().Be("Captured");

            var other = one == buyer ? seller : buyer;
            seen.GetProperty("otherParty").GetProperty("userId").GetGuid().Should().Be(other.Id);
            seen.GetProperty("otherParty").GetProperty("name").GetString().Should().Be(other.Name);
        }

        foreach (var path in new[] { $"{Direct}/{payment}", $"{Financial}/payment-intents/{payment}" })
        {
            (await stranger.Client.GetAsync(path)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task The_list_of_what_came_in_goes_on_after_its_first_page()
    {
        var (seller, item) = await SellerWithItemAsync(quantity: 3);
        var paid = new List<Guid>();

        foreach (var _ in Enumerable.Range(0, 3))
        {
            paid.Add(await PaidForAsync(await WithMoneyAsync(Price), Item, item, Price));
        }

        var first = (await seller.GetAsync($"{Direct}/received?take=2")).EnumerateArray()
            .Select(row => row.GetProperty("payment")).ToList();
        var seen = first.Select(row => row.GetProperty("paymentIntentId").GetGuid()).ToList();
        var last = first[^1].GetProperty("createdAt").GetDateTimeOffset();

        var rest = (await seller.GetAsync(
                $"{Direct}/received?take=2&before={Uri.EscapeDataString(last.ToString("O"))}"
                + string.Concat(seen.Select(id => $"&excludeIds={id}")))).EnumerateArray()
            .Select(row => row.GetProperty("payment").GetProperty("paymentIntentId").GetGuid()).ToList();

        seen.Should().HaveCount(2);
        seen.Concat(rest).Should().BeEquivalentTo(paid);
    }

    // ── Their data ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_a_member_was_paid_is_in_their_download_without_whoever_paid()
    {
        var (buyer, seller, payment) = await PaidAsync();

        var sections = await Factory.ExportModuleAsync("Financial", seller.Id);
        var received = sections.Single(section => section.DataSet == "payments from other members");

        var words = JsonSerializer.Serialize(received.Records);
        words.Should().Contain(payment.ToString()).And.Contain("Bicycle").And.NotContain(buyer.Id.ToString());
        (await Factory.PreviewModuleAsync("Financial", seller.Id))
            .Single(result => result.DataSet == "payments from other members").RecordsAffected.Should().Be(1);
        (await Factory.PreviewModuleAsync("Financial", buyer.Id))
            .Single(result => result.DataSet == "payments from other members").RecordsAffected.Should().Be(0);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private async Task NothingMovedAsync(ListingPerson buyer, decimal had, ListingPerson seller, Guid item)
    {
        (await BalanceAsync(buyer)).Should().Be(had);
        (await BalanceAsync(seller)).Should().Be(0m);
        (await StatusOfAsync(item)).Should().Be(ListingStatus.Active);
        (await Factory.ReadAsync(db => db.Set<PaymentIntent>().AsNoTracking()
            .CountAsync(payment => payment.PayerUserId == buyer.Id))).Should().Be(0);
    }

    private static async Task<JsonElement> QuoteAsync(ListingPerson person, string kind, Guid id) =>
        await person.GetAsync($"{Direct}/quote?subjectType={kind}&subjectId={id}");

    private async Task FreezeAsync(ListingPerson person, bool frozen) =>
        await Factory.ChangeAsync(async db =>
        {
            var wallet = await db.Set<Wallet>().SingleAsync(row =>
                row.OwnerId == person.Id && row.WalletType == WalletType.Primary && row.Currency == "MUR");

            if (frozen)
            {
                wallet.Freeze("Somebody looks into it.", DateTimeOffset.UtcNow);
            }
            else
            {
                wallet.Activate(DateTimeOffset.UtcNow);
            }
        });

    private async Task<int> WalletsAsync(params ListingPerson[] people)
    {
        var ids = people.Select(person => person.Id).ToList();

        return await Factory.ReadAsync(async db =>
            await db.Set<Wallet>().CountAsync(wallet => ids.Contains(wallet.OwnerId))
            + await db.Set<FinancialAccount>().CountAsync(account => ids.Contains(account.OwnerId)));
    }

    /// <summary>The chat that a listing opens, which is the one its sale ends.</summary>
    private static async Task<string> OpenChatAsync(ListingPerson person, Guid item) =>
        (await DataAsync(await person.PostAsync(
            $"{Marketplace}/listings/{item}/conversation", new { message = "Is it still there?" })))
        .GetProperty("externalConversationId").GetString()!;

    private static Task<HttpResponseMessage> WriteAsync(ListingPerson person, string chat) =>
        person.PostAsync(
            $"/api/v1/conversations/{chat}/messages",
            new { text = "When can I come?", localId = Guid.NewGuid().ToString("N") });
}
