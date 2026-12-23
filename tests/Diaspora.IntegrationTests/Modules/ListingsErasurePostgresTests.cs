using System.Globalization;
using System.Net;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Neighborhoods;
using Diaspora.Modules.Housing.Domain.Reports;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Modules.Housing.Domain.Reviews;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Modules.Housing.Domain.Viewings;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Reports;
using Diaspora.Modules.Marketplace.Domain.Reservations;
using Diaspora.Modules.Marketplace.Domain.Reviews;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PR 5b's two providers — Marketplace and Housing — run by the platform's own account erasure on PostgreSQL
/// (22 Dec 2026).
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's erasure can run them where the
/// platform runs. An item's stock and a home's units go back through an UPDATE of their own, on the connection and
/// inside the transaction the erasure's save has open, and only here could one of those wait for the other. What
/// belongs to a row is kept here as columns of it and as rows beside it, and is read back with it. And whether an
/// address is left <i>anywhere</i> is asked of every table there is, in the types a deployment keeps them in. Skipped
/// unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class ListingsErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Market = ListingsTestDriver.Marketplace;
    private const string Homes = ListingsTestDriver.Housing;

    private static readonly string[] Modules = ["Marketplace", "Housing"];

    public ListingsErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_both_providers_on_postgres_and_leaves_other_people_what_is_theirs()
    {
        var member = await PersonAsync();
        var (kofi, rival) = (await PersonAsync(), await PersonAsync());
        var (ana, ben) = (await PersonAsync(), await PersonAsync());

        var theirs = await SeedOthersAsync(member, kofi, rival);
        var own = await SeedOwnAsync(member, ana, ben);
        await Factory.DrainOutboxAsync();

        var id = UserId.From(member.Id);
        (await Factory.TablesHoldingAsync(own.Street)).Should().NotBeEmpty("or looking for it below proves nothing");
        (await Factory.TablesHoldingAsync(own.Pin)).Should().NotBeEmpty("or looking for it below proves nothing");
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        AccountErasureReceipt preview;

        using (var scope = Factory.Services.CreateScope())
        {
            preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().PreviewAsync(member.Id);
        }

        preview.Failures.Should().NotContain(Modules,
            "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
        preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);

        var receipt = await EraseAsync(member.Id);

        receipt.Failures.Should().NotContain(Modules,
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        // What was promised is what was done.
        foreach (var module in Modules)
        {
            Of(preview, module).ShouldMatchErasure(Of(receipt, module));
        }

        await Factory.DrainOutboxAsync();

        // Buying: the purchase is left and nothing else, the item is back on sale, and the rating is the rival's.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<ListingOffer>().IgnoreQueryFilters().CountAsync(row => row.BuyerUserId == id)).Should().Be(0);
            (await db.Set<ListingReservation>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                    .Where(row => row.BuyerUserId == id)
                    .ToListAsync())
                .Should().ContainSingle().Which.Should().Match<ListingReservation>(row =>
                    row.Id == ListingReservationId.From(theirs.Purchase) && row.Status == ReservationStatus.Completed && row.Window.Place == null);
            (await db.Set<SellerReview>().CountAsync(row => row.ReviewerId == id)).Should().Be(0);
            (await db.Set<MarketplaceListing>().AsNoTracking().SingleAsync(row => row.Id == MarketplaceListingId.From(theirs.Reserved)))
                .Should().Match<MarketplaceListing>(row => row.Inventory.Available == 2 && row.Status == ListingStatus.Active);

            var seller = await db.Set<SellerProfile>().AsNoTracking().SingleAsync(row => row.Id == SellerProfileId.From(theirs.Seller));
            seller.ReviewSummary.TotalReviews.Should().Be(1);
            seller.ReviewSummary.Average.Should().Be(5);
            (await db.Set<ListingReport>().AsNoTracking().SingleAsync(row => row.ListingId == MarketplaceListingId.From(theirs.Offered)))
                .IsReporterForgotten.Should().BeTrue();

            return true;
        });

        // Looking for a home: the same, where they lived in place of what they bought.
        await Factory.ReadAsync(async db =>
        {
            (await db.Set<HousingViewing>().IgnoreQueryFilters().CountAsync(row => row.SeekerUserId == id)).Should().Be(0);
            (await db.Set<HousingReservation>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                    .Where(row => row.SeekerUserId == id)
                    .ToListAsync())
                .Should().ContainSingle().Which.Should().Match<HousingReservation>(row =>
                    row.Id == HousingReservationId.From(theirs.Tenancy)
                    && row.Status == HousingReservationStatus.Occupied && row.Message == null);
            (await db.Set<LandlordReview>().CountAsync(row => row.ReviewerId == id)).Should().Be(0);
            (await db.Set<NeighborhoodInsight>().IgnoreQueryFilters().CountAsync(row => row.AuthorId == id)).Should().Be(0);
            (await db.Set<NeighborhoodInsight>().AsNoTracking().SingleAsync(row => row.Id == NeighborhoodInsightId.From(theirs.Insight)))
                .EndorsementCount.Should().Be(0);
            (await db.Set<HousingListing>().AsNoTracking().SingleAsync(row => row.Id == HousingListingId.From(theirs.Hostel)))
                .Should().Match<HousingListing>(row =>
                    row.Availability.AvailableUnits == 3 && row.Status == HousingListingStatus.Available);

            var landlord = await db.Set<LandlordProfile>().AsNoTracking().SingleAsync(row => row.Id == LandlordProfileId.From(theirs.Landlord));
            landlord.ReviewSummary.TotalReviews.Should().Be(1);
            landlord.ReviewSummary.Average.Should().Be(5);
            (await db.Set<HousingReport>().AsNoTracking().SingleAsync(row => row.ListingId == HousingListingId.From(theirs.Hostel)))
                .IsReporterForgotten.Should().BeTrue();

            return true;
        });

        // Selling and letting: what somebody dealt with is closed and emptied, and what nobody did is gone.
        await Factory.ReadAsync(async db =>
        {
            var seller = SellerProfileId.From(own.Seller);
            (await db.Set<SellerProfile>().AsNoTracking().SingleAsync(row => row.Id == seller))
                .Should().Match<SellerProfile>(row => row.Status == SellerStatus.Closed && !row.HoldsOwnersDetails);
            var listings = await db.Set<MarketplaceListing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                .Where(row => row.SellerId == seller)
                .ToListAsync();
            listings.Select(row => row.Id.Value).Should().BeEquivalentTo([own.Offered, own.Reserved]);
            listings.Should().OnlyContain(row => row.Status == ListingStatus.Archived && !row.HoldsSellersDetails);

            var landlord = LandlordProfileId.From(own.Landlord);
            (await db.Set<LandlordProfile>().AsNoTracking().SingleAsync(row => row.Id == landlord))
                .Should().Match<LandlordProfile>(row => row.Status == LandlordStatus.Closed && !row.HoldsOwnersDetails);
            var homes = await db.Set<HousingListing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                .Where(row => row.LandlordId == landlord)
                .ToListAsync();
            homes.Select(row => row.Id.Value).Should().BeEquivalentTo([own.Flat, own.House]);
            homes.Should().OnlyContain(row =>
                row.Status == HousingListingStatus.Archived && !row.HoldsLandlordsDetails && row.Address == PropertyAddress.Undisclosed);

            return true;
        });

        (await Factory.TablesHoldingAsync(own.Street)).Should().BeEmpty("the exact address goes first of all");
        (await Factory.TablesHoldingAsync(own.Pin)).Should().BeEmpty();
        (await Factory.StoredAsync(own.Files)).Should().Be(0);
        (await Factory.PlacementStatusAsync(own.BoostOfPump)).Should().Be(PlacementStatus.Cancelled);
        (await Factory.PlacementStatusAsync(own.BoostOfAnnexe)).Should().Be(PlacementStatus.Cancelled);

        // Everybody on the other side is told, and can still open what they were told about.
        (await ToldAsync(kofi)).Should().BeEquivalentTo(
            "marketplace.offer.withdrawn", "marketplace.reservation.cancelled.by-buyer",
            "housing.viewing.request.withdrawn", "housing.reservation.withdrawn");
        (await ToldAsync(ana)).Should().BeEquivalentTo("marketplace.offer.seller-closed", "housing.viewing.cancelled");
        (await ToldAsync(ben)).Should().BeEquivalentTo("marketplace.reservation.seller-closed");

        foreach (var (reader, page, title) in new[]
                 {
                     (ana, $"{Market}/listings/{own.Offered}", "Road bicycle"), (ben, $"{Market}/listings/{own.Reserved}", "Tandem"),
                     (ana, $"{Homes}/listings/{own.Flat}", "Sunny flat"), (ben, $"{Homes}/listings/{own.House}", "House with a garden")
                 })
        {
            (await reader.GetAsync(page)).GetProperty("title").GetString().Should().Be(title);
            (await kofi.Client.GetAsync(page)).StatusCode.Should().Be(HttpStatusCode.NotFound, "it is nothing to do with them");
        }

        // The whole thing again, as a sweep that was interrupted would run it, finds only what is kept.
        var again = await EraseAsync(member.Id);
        again.Failures.Should().NotContain(Modules);
        again.Results.Where(result => Modules.Contains(result.Module))
            .Should().OnlyContain(result => result.Outcome == ErasureOutcome.NothingHeld || result.Outcome == ErasureOutcome.Retained);
    }

    private static List<ErasureResult> Of(AccountErasureReceipt receipt, string module) =>
        receipt.Results.Where(result => result.Module == module).ToList();

    private async Task<AccountErasureReceipt> EraseAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        var receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member);

        // The caller's save, as the sweep makes it after the service returns.
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return receipt;
    }

    /// <summary>What each of these people is told by an ending. What they were told on the way there is another matter.</summary>
    private async Task<List<string>> ToldAsync(ListingPerson person) =>
        (await Factory.NoticesAsync(person.Id))
            .Select(notice => notice.TemplateKey)
            .Where(key => key.Contains("cancelled", StringComparison.Ordinal)
                || key.Contains("withdrawn", StringComparison.Ordinal)
                || key.Contains("closed", StringComparison.Ordinal))
            .ToList();

    // ── Seeding ──────────────────────────────────────────────────────────────────────────────

    private sealed record Theirs(
        Guid Seller, Guid Offered, Guid Reserved, Guid Purchase, Guid Landlord, Guid Hostel, Guid Tenancy, Guid Insight);

    private sealed record Own(
        Guid Seller, Guid Offered, Guid Reserved, Guid Landlord, Guid Flat, Guid House, string Street, string Pin,
        IReadOnlyList<StoredFile> Files, Guid BoostOfPump, Guid BoostOfAnnexe);

    private async Task<ListingPerson> PersonAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    /// <summary>
    /// The member at somebody else's: something they offered for, reserved and bought, and somewhere they asked to
    /// see, asked for and moved into. The rival reviewed both as well, so that there is a rating left to count again.
    /// </summary>
    private async Task<Theirs> SeedOthersAsync(ListingPerson member, ListingPerson kofi, ListingPerson rival)
    {
        var seller = await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var offered = await kofi.ItemAsync("Road bicycle");
        var reserved = await kofi.ItemAsync("Child's bicycle", quantity: 2);
        var sold = await kofi.ItemAsync("Folding bicycle", quantity: 3);
        await rival.ReviewSellerAsync(seller, await rival.BuyItemAsync(kofi, sold), 5, "Rides well.");
        await member.MakeOfferAsync(offered);
        await member.ReserveItemAsync(reserved);
        var purchase = await member.BuyItemAsync(kofi, sold);
        await member.ReviewSellerAsync(seller, purchase, 2, "It squeaks.");
        await member.ReportItemAsync(offered, "The frame number was filed off.");

        var landlord = await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var hostel = await kofi.HomeAsync("Hostel by the park", units: 3);
        var house = await kofi.HomeAsync("House by the sea", units: 2);
        await rival.ReviewLandlordAsync(landlord, await rival.RentAsync(kofi, house), 5, "Repairs the same day.");
        await member.AskToViewAsync(hostel);
        await member.AskForHomeAsync(hostel);
        var tenancy = await member.RentAsync(kofi, house);
        await member.ReviewLandlordAsync(landlord, tenancy, 2, "The wall was wet.");
        await member.ReportHomeAsync(hostel, "The photos are of another house.");

        await member.WriteAboutPlaceAsync("The market on the corner starts at five.");
        var insight = await kofi.WriteAboutPlaceAsync("The buses run all night.");
        await Factory.ChangeAsync(async db =>
            (await db.Set<NeighborhoodInsight>().SingleAsync(row => row.Id == NeighborhoodInsightId.From(insight)))
                .Approve(UserId.New(), null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await member.AgreeWithAsync(insight);

        return new Theirs(seller, offered, reserved, purchase, landlord, hostel, tenancy, insight);
    }

    /// <summary>
    /// Somebody else at the member's: one item each for Ana and for Ben and one that nobody wanted, and a home Ana is
    /// to see, one Ben lives in and one that nobody asked about.
    /// </summary>
    private async Task<Own> SeedOwnAsync(ListingPerson member, ListingPerson ana, ListingPerson ben)
    {
        // A door and a pin that no other row in the database has, so that they can be looked for everywhere.
        var street = $"Rue {Guid.NewGuid():N}";
        var pin = $"-20.2{Random.Shared.Next(1_000, 9_999)}7";
        var latitude = double.Parse(pin, CultureInfo.InvariantCulture);

        var seller = await member.SellerAsync("Ama Mensah");
        var offered = await member.ItemAsync("Road bicycle");
        var reserved = await member.ItemAsync("Tandem");
        var pump = await member.ItemAsync("Pump");
        await ana.MakeOfferAsync(offered);
        await ben.ReserveItemAsync(reserved);

        var landlord = await member.LandlordAsync("Ama Mensah");
        var flat = await member.HomeAsync("Sunny flat", street: street, latitude: latitude);
        var house = await member.HomeAsync("House with a garden", street: street, latitude: latitude);
        var annexe = await member.HomeAsync("Annexe", street: street, latitude: latitude);
        await member.AgreeAsync(await ana.AskToViewAsync(flat), DateTimeOffset.UtcNow.AddDays(4));
        await ben.RentAsync(member, house);

        var photos = await Factory.ReadAsync(async db =>
            (await db.Set<MarketplaceListing>().AsNoTracking().AsSplitQuery()
                    .Where(row => row.SellerId == SellerProfileId.From(seller))
                    .ToListAsync())
                .SelectMany(row => row.MediaReferences.Select(photo => photo.MediaId))
                .Concat((await db.Set<HousingListing>().AsNoTracking().AsSplitQuery()
                        .Where(row => row.LandlordId == LandlordProfileId.From(landlord))
                        .ToListAsync())
                    .SelectMany(row => row.MediaReferences.Select(photo => photo.MediaId)))
                .ToArray());
        photos.Should().HaveCount(6);

        return new Own(
            seller, offered, reserved, landlord, flat, house, street, pin,
            await Factory.FilesAsync(photos),
            await Factory.BoostAsync(MonetizationSubjectType.MarketplaceListing, pump, member.Id),
            await Factory.BoostAsync(MonetizationSubjectType.HousingListing, annexe, member.Id));
    }
}
