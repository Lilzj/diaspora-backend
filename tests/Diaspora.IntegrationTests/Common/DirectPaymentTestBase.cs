using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;
using MarketplaceListingId = Diaspora.SharedKernel.Identity.MarketplaceListingId;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Members who pay each other from their wallets, over HTTP (1 Jan 2027). Everything for sale costs 7,500 rupees here,
/// and every sum is in rupees.
/// </summary>
public abstract class DirectPaymentTestBase : PlacementTestBase
{
    protected const string Direct = $"{Financial}/direct-payments";

    protected const string Item = "MarketplaceListing";

    protected const string Home = "HousingListing";

    /// <summary>What <see cref="ListingsTestDriver.ItemAsync"/> asks for one.</summary>
    protected const decimal Price = 7_500m;

    protected DirectPaymentTestBase(PlacementWebApplicationFactory factory) : base(factory) { }

    /// <summary>A member with so much in their wallet.</summary>
    protected async Task<ListingPerson> WithMoneyAsync(decimal rupees)
    {
        var person = await BuyerAsync();

        if (rupees > 0)
        {
            await FillWalletAsync(person, rupees);
        }

        return person;
    }

    /// <summary>A member who sells one thing, or as many of it as is said.</summary>
    protected async Task<(ListingPerson Seller, Guid Item)> SellerWithItemAsync(int quantity = 1)
    {
        var seller = await BuyerAsync();
        await seller.SellerAsync("Amara");

        return (seller, await seller.ItemAsync("Bicycle", quantity: quantity));
    }

    protected async Task<(ListingPerson Landlord, Guid Home)> LandlordWithHomeAsync(decimal? deposit = 9_000m, int units = 1)
    {
        var landlord = await BuyerAsync();
        await landlord.LandlordAsync("Amara");

        return (landlord, await landlord.HomeAsync("Two rooms", units: units, deposit: deposit));
    }

    /// <summary>A bicycle that somebody has paid for. The buyer has nothing left, and the seller has the whole price.</summary>
    protected async Task<(ListingPerson Buyer, ListingPerson Seller, Guid Payment)> PaidAsync()
    {
        var (seller, item) = await SellerWithItemAsync();
        var buyer = await WithMoneyAsync(Price);
        var payment = await PaidForAsync(buyer, Item, item, Price);
        await Factory.DrainOutboxAsync();

        return (buyer, seller, payment);
    }

    protected static Task<HttpResponseMessage> PayForAsync(
        ListingPerson buyer, string subjectType, Guid subjectId, decimal amount, Guid? key = null, string currency = "MUR") =>
        buyer.PostAsync(
            Direct, new { subjectType, subjectId, amount, currency, idempotencyKey = (key ?? Guid.NewGuid()).ToString("N") });

    protected static async Task<Guid> PaidForAsync(ListingPerson buyer, string subjectType, Guid subjectId, decimal amount) =>
        (await DataAsync(await PayForAsync(buyer, subjectType, subjectId, amount))).GetProperty("paymentIntentId").GetGuid();

    protected static Task<HttpResponseMessage> GiveBackAsync(
        ListingPerson seller, Guid payment, decimal? amount = null, Guid? key = null, string? note = null) =>
        seller.PostAsync(
            $"{Direct}/{payment}/give-back", new { amount, note, idempotencyKey = key ?? Guid.NewGuid() });

    /// <summary>Puts money into a wallet the way every other sum gets there: as two entries in the ledger.</summary>
    protected async Task FillWalletAsync(ListingPerson person, decimal rupees) =>
        await Factory.MoveIntoWalletAsync(person.Id, rupees);

    /// <summary>They have spent it on something else.</summary>
    protected async Task SpendAsync(ListingPerson person, decimal rupees) =>
        await Factory.MoveIntoWalletAsync(person.Id, -rupees);

    /// <summary>Leaves a member with the wallets of one currency, or with no money account at all.</summary>
    protected async Task OnlyHasWalletInAsync(ListingPerson person, string? currency)
    {
        ArgumentNullException.ThrowIfNull(person);

        // Registering opens an account in the background. Once that is done nothing opens one unasked.
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        db.RemoveRange(await db.Set<Wallet>().Where(wallet => wallet.OwnerId == person.Id).ToListAsync());
        db.RemoveRange(await db.Set<FinancialAccount>().Where(account => account.OwnerId == person.Id).ToListAsync());
        await db.SaveChangesAsync();

        if (currency is not null)
        {
            await scope.ServiceProvider.GetRequiredService<FinancialIdentityService>()
                .GetOrCreateAsync(person.Id, FinancialAccountType.Personal, currency);
            await db.SaveChangesAsync();
        }

        (await Factory.ReadAsync(read => read.Set<Wallet>().AsNoTracking()
                .Where(wallet => wallet.OwnerId == person.Id).Select(wallet => wallet.Currency).Distinct().ToListAsync()))
            .Should().BeEquivalentTo(currency is null ? Array.Empty<string>() : [currency]);
    }

    /// <summary>What is in somebody's wallet, in rupees.</summary>
    protected Task<decimal> BalanceAsync(ListingPerson person) => Factory.RupeesAsync(person.Id);

    protected async Task<ListingStatus> StatusOfAsync(Guid item) =>
        await Factory.ReadAsync(db => db.Set<MarketplaceListing>().AsNoTracking()
            .Where(listing => listing.Id == MarketplaceListingId.From(item))
            .Select(listing => listing.Status)
            .SingleAsync());

    /// <summary>Every line that a payment and what went back of it left in the ledger.</summary>
    protected async Task<List<LedgerEntry>> LinesOfAsync(ListingPerson person) =>
        await Factory.ReadAsync(async db =>
        {
            var wallets = await db.Set<Wallet>().AsNoTracking()
                .Where(wallet => wallet.OwnerId == person.Id).Select(wallet => wallet.Id).ToListAsync();
            var transactions = await db.Set<LedgerEntry>().AsNoTracking()
                .Where(entry => wallets.Contains(entry.WalletId)
                    && entry.EntryType != LedgerEntryType.Adjustment)
                .Select(entry => entry.TransactionId).Distinct().ToListAsync();

            return await db.Set<LedgerEntry>().AsNoTracking()
                .Where(entry => transactions.Contains(entry.TransactionId)).ToListAsync();
        });

    /// <summary>What a member was told about money between them and another member, oldest first.</summary>
    protected async Task<List<string>> HeardAsync(ListingPerson person)
    {
        ArgumentNullException.ThrowIfNull(person);
        await Factory.DrainOutboxAsync();

        return
        [
            .. (await Factory.NoticesAsync(person.Id))
                .Where(notice => notice.TemplateKey.StartsWith("billing.", StringComparison.Ordinal))
                .Select(notice => notice.Title)
        ];
    }

    /// <summary>How a payment stands: its state, what went back of it and what is left, in rupees.</summary>
    protected static async Task<(string? Status, decimal Refunded, decimal Left)> StandingAsync(
        ListingPerson person, Guid payment)
    {
        var read = await person.GetAsync($"{Financial}/payment-intents/{payment}");

        return (
            read.GetProperty("status").GetString(),
            Rupees(read.GetProperty("refunded")),
            Rupees(read.GetProperty("refundableRemaining")));
    }

    protected static decimal Rupees(JsonElement money) => money.GetProperty("minorUnits").GetInt64() / 100m;

    protected static string? Text(JsonElement from, string name) =>
        from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
