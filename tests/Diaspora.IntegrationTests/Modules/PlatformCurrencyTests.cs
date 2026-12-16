using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Catalog;
using Diaspora.Modules.Financial.Domain.Subscriptions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Platform.Services.Abstractions;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// One currency for what the platform sells (16 Dec 2026).
/// <para>
/// Every product and plan was seeded in GBP, so a member in Mauritius was offered a job boost at
/// "British Pound 19.99" and an ad campaign from GBP 25. The owner chose one currency for a global
/// app: everybody sees and pays the same price in US dollars, and the card's issuer converts it.
/// The figures did not change. Seeding never overwrites, so the seeder moves a row created before
/// the change, but only while it still holds its seeded GBP price.
/// </para>
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class PlatformCurrencyTests : PooledIdentityTestBase
{
    public PlatformCurrencyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_catalogue_prices_every_product_in_US_dollars()
    {
        await SignInAsync();

        var products = await ListAsync("/api/v1/financial/catalog");
        var currencies = products
            .Where(product => product.TryGetProperty("price", out var price) && price.ValueKind == JsonValueKind.Object)
            .Select(product => product.GetProperty("price").GetProperty("currency").GetString())
            .ToList();

        currencies.Should().HaveCountGreaterThanOrEqualTo(10, "the sweep has to find the priced products it checks");
        currencies.Should().OnlyContain(currency => currency == "USD");
    }

    [Fact]
    public async Task Every_subscription_plan_is_priced_in_US_dollars()
    {
        await SignInAsync();

        var plans = await ListAsync("/api/v1/financial/subscriptions/plans");
        var currencies = plans.Select(plan => plan.GetProperty("price").GetProperty("currency").GetString()).ToList();

        currencies.Should().HaveCountGreaterThanOrEqualTo(4, "the sweep has to find the plans it checks");
        currencies.Should().OnlyContain(currency => currency == "USD");
    }

    [Fact]
    public async Task A_product_left_on_its_GBP_seed_price_moves_to_dollars_and_an_operators_price_stays()
    {
        const string seededBoost = "marketplace.listing.boost.7d";   // seeded at 4.99
        const string repriced = "events.listing.featured.14d";       // seeded at 9.99

        await WithProductsAsync((products, now) =>
        {
            products[seededBoost].SetPrice(Money.FromAmount(4.99m, "GBP"), products[seededBoost].PricingPolicyKey, now);
            products[repriced].SetPrice(Money.FromAmount(3.00m, "GBP"), products[repriced].PricingPolicyKey, now);
        }, seededBoost, repriced);

        try
        {
            await Factory.Services.GetRequiredService<FinancialCatalogSeeder>().SeedAsync();

            var after = await ReadProductsAsync(seededBoost, repriced);

            after[seededBoost].Should().Be(Money.FromAmount(4.99m, "USD"), "it still held exactly its seeded price");
            after[repriced].Should().Be(
                Money.FromAmount(3.00m, "GBP"), "an operator repriced it, and seeding never overwrites an operator");
        }
        finally
        {
            await WithProductsAsync((products, now) =>
                products[repriced].SetPrice(Money.FromAmount(9.99m, "USD"), products[repriced].PricingPolicyKey, now),
                repriced);
        }
    }

    [Fact]
    public async Task A_product_that_named_the_pound_takes_its_new_words_when_it_moves()
    {
        const string bundle = "credit.bundle.25";

        await WithProductsAsync((products, now) =>
        {
            var product = products[bundle];
            product.SetPrice(Money.FromAmount(25.00m, "GBP"), product.PricingPolicyKey, now);
            product.SetPresentation(
                "£25 credit bundle",
                "Twenty-five pounds of platform credit, spendable on anything here.",
                product.SortOrder,
                now);
        }, bundle);

        await Factory.Services.GetRequiredService<FinancialCatalogSeeder>().SeedAsync();

        using var scope = Factory.Services.CreateScope();
        var moved = await scope.ServiceProvider.GetRequiredService<IMonetizationProductRepository>()
            .FindByCodeAsync(bundle);

        moved!.Price.Should().Be(Money.FromAmount(25.00m, "USD"));
        moved.Name.Should().Be("$25 credit bundle", "a price in dollars under a name in pounds is two figures");
        moved.Description.Should().Be("Twenty-five dollars of platform credit, spendable on anything here.");
    }

    [Fact]
    public async Task A_plan_left_on_its_GBP_seed_price_moves_to_dollars_and_an_operators_price_stays()
    {
        const string seededPremium = "premium.monthly";   // seeded at 7.99
        const string repriced = "provider.monthly";       // seeded at 29.99

        await WithPlansAsync((plans, now) =>
        {
            plans[seededPremium].Reprice(Money.FromAmount(7.99m, "GBP"), now);
            plans[repriced].Reprice(Money.FromAmount(25.00m, "GBP"), now);
        }, seededPremium, repriced);

        try
        {
            await Factory.Services.GetRequiredService<FinancialCatalogSeeder>().SeedAsync();

            var after = await ReadPlansAsync(seededPremium, repriced);

            after[seededPremium].Should().Be(("USD", 799L));
            after[repriced].Should().Be(("GBP", 2500L), "an operator repriced it, and seeding never overwrites an operator");
        }
        finally
        {
            await WithPlansAsync((plans, now) => plans[repriced].Reprice(Money.FromAmount(29.99m, "USD"), now), repriced);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private async Task SignInAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
    }

    private async Task<List<JsonElement>> ListAsync(string route)
    {
        var response = await HttpClient.GetAsync(route);
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);
        var data = document.RootElement.GetProperty("data");
        var list = data.ValueKind == JsonValueKind.Array ? data : data.GetProperty("items");

        return list.EnumerateArray().Select(item => item.Clone()).ToList();
    }

    private async Task WithProductsAsync(
        Action<Dictionary<string, MonetizationProduct>, DateTimeOffset> change, params string[] codes)
    {
        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IMonetizationProductRepository>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var products = new Dictionary<string, MonetizationProduct>();

        foreach (var code in codes)
        {
            products[code] = (await repository.FindByCodeAsync(code))
                ?? throw new InvalidOperationException($"The catalogue has no {code}.");
        }

        change(products, clock.UtcNow);

        foreach (var product in products.Values)
        {
            repository.Update(product);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<Dictionary<string, Money?>> ReadProductsAsync(params string[] codes)
    {
        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IMonetizationProductRepository>();
        var prices = new Dictionary<string, Money?>();

        foreach (var code in codes)
        {
            prices[code] = (await repository.FindByCodeAsync(code))?.Price;
        }

        return prices;
    }

    private async Task WithPlansAsync(
        Action<Dictionary<string, SubscriptionPlan>, DateTimeOffset> change, params string[] codes)
    {
        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISubscriptionPlanRepository>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var plans = new Dictionary<string, SubscriptionPlan>();

        foreach (var code in codes)
        {
            plans[code] = (await repository.FindByCodeAsync(code))
                ?? throw new InvalidOperationException($"There is no {code} plan.");
        }

        change(plans, clock.UtcNow);

        foreach (var plan in plans.Values)
        {
            repository.Update(plan);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<Dictionary<string, (string Currency, long MinorUnits)>> ReadPlansAsync(params string[] codes)
    {
        using var scope = Factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISubscriptionPlanRepository>();
        var prices = new Dictionary<string, (string Currency, long MinorUnits)>();

        foreach (var code in codes)
        {
            var plan = (await repository.FindByCodeAsync(code))
                ?? throw new InvalidOperationException($"There is no {code} plan.");
            prices[code] = (plan.Currency, plan.PriceMinorUnits);
        }

        return prices;
    }
}
