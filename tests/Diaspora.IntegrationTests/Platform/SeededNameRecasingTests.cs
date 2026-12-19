using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Currencies;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Modules.Guides.Domain.Categories;
using Diaspora.Modules.Guides.Domain.Intelligence;
using Diaspora.Modules.Guides.Domain.Knowledge;
using Diaspora.Modules.Guides.Infrastructure.Hosting;
using Diaspora.Modules.Housing.Domain.Catalog;
using Diaspora.Modules.Housing.Infrastructure.Hosting;
using Diaspora.Modules.Jobs.Domain.Catalog;
using Diaspora.Modules.Jobs.Infrastructure.Hosting;
using Diaspora.Modules.Marketplace.Domain.Catalog;
using Diaspora.Modules.Marketplace.Infrastructure.Hosting;
using Diaspora.Modules.Providers.Domain.Categories;
using Diaspora.Modules.Providers.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.Platform.Modules.Seeding;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Platform;

/// <summary>
/// A catalogue created before its names moved to sentence case takes the new capitals on the next
/// start, and a name staff chose stays theirs (19 Dec 2026).
/// <para>
/// Seeding creates and never overwrites, so without this production would have kept "Food &amp;
/// Restaurants" and "Getting Started" for ever. Each case puts one row back to its old Title Case
/// and gives another a name staff might choose, runs the catalogue's own seeder, and checks that
/// only the first moved. The rows are put back afterwards: the Platform classes share a database.
/// </para>
/// </summary>
[Collection(PlatformCollection.Name)]
public sealed class SeededNameRecasingTests : PooledIdentityTestBase
{
    public SeededNameRecasingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public Task A_guide_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<GuideCategory, GuideCategorySeeder>(
            row => row.Key, "getting-started", "Getting Started", "Getting started", "lifestyle", "Everyday life");

    [Fact]
    public Task A_knowledge_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<KnowledgeCategory, KnowledgeCatalogueSeeder>(
            row => row.Key, "cost-of-living", "Cost of Living", "Cost of living", "family", "Family and children");

    [Fact]
    public Task A_provider_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<ServiceCategory, ServiceCategorySeeder>(
            row => row.Slug.Value, "food-restaurants", "Food & Restaurants", "Food & restaurants", "hair-beauty", "Salons");

    [Fact]
    public Task A_listing_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<ListingCategory, MarketplaceCatalogueSeeder>(
            row => row.Key, "mobile-phones", "Mobile Phones", "Mobile phones", "toys", "Toys and games");

    [Fact]
    public Task A_notice_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<NoticeCategory, NoticeCategorySeeder>(
            row => row.Key, "visa-advisories", "Visa Advisories", "Visa advisories", "public-holidays", "Bank holidays");

    [Fact]
    public Task An_accommodation_type_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<AccommodationType, HousingCatalogueSeeder>(
            row => row.Key, "private-room", "Private Room", "Private room", "guest-house", "Guesthouse");

    [Fact]
    public Task A_housing_amenity_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<HousingAmenity, HousingCatalogueSeeder>(
            row => row.Key, "wheelchair-access", "Wheelchair Access", "Wheelchair access", "accessible-bathroom", "Wet room");

    [Fact]
    public Task A_currency_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<CurrencyDefinition, FinancialCatalogSeeder>(
            row => row.Code, "USD", "US Dollar", "US dollar", "CAD", "Canadian dollars");

    [Fact]
    public Task A_community_fund_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<ContributionFund, FinancialCatalogSeeder>(
            row => row.Code, "community.fund", "Community Fund", "Community fund", "emergency.relief", "Emergency appeal");

    [Fact]
    public Task A_job_category_takes_its_seeds_capitals_and_a_staff_name_stays() =>
        RecasesAsync<JobCategory, JobCategorySeeder>(
            row => row.Key, "skilled-trades", "Skilled Trades", "Skilled trades", "retail", "Shops and retail");

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private async Task RecasesAsync<TEntity, TSeeder>(
        Func<TEntity, string> keyOf,
        string key,
        string former,
        string seeded,
        string otherKey,
        string staffName)
        where TEntity : class
        where TSeeder : IReferenceDataSeeder
    {
        var otherSeeded = await NameAsync(keyOf, otherKey);

        await RenameAsync(keyOf, key, former);
        await RenameAsync(keyOf, otherKey, staffName);

        try
        {
            await Factory.Services.GetRequiredService<TSeeder>().SeedAsync();

            (await NameAsync(keyOf, key)).Should().Be(seeded, "it still held the seed's own words, in Title Case");
            (await NameAsync(keyOf, otherKey)).Should().Be(
                staffName, "staff renamed it, and seeding never overwrites staff");
        }
        finally
        {
            await RenameAsync(keyOf, key, seeded);
            await RenameAsync(keyOf, otherKey, otherSeeded);
        }
    }

    private async Task<string> NameAsync<TEntity>(Func<TEntity, string> keyOf, string key)
        where TEntity : class
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var row = (await context.Set<TEntity>().IgnoreQueryFilters().AsNoTracking().ToListAsync())
            .Single(entity => keyOf(entity) == key);

        return (string)context.Entry(row).Property("Name").CurrentValue!;
    }

    /// <summary>Sets a row's name as staff would see it stored, past the aggregate's own rules.</summary>
    private async Task RenameAsync<TEntity>(Func<TEntity, string> keyOf, string key, string name)
        where TEntity : class
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var row = (await context.Set<TEntity>().IgnoreQueryFilters().ToListAsync())
            .Single(entity => keyOf(entity) == key);

        context.Entry(row).Property("Name").CurrentValue = name;
        await context.SaveChangesAsync();
    }
}
