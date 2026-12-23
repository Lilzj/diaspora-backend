using System.Linq.Expressions;
using System.Net;
using System.Text.Json;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Analytics;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Promotions;
using Diaspora.Modules.Marketplace.Domain.Reports;
using Diaspora.Modules.Marketplace.Domain.Reservations;
using Diaspora.Modules.Marketplace.Domain.Reviews;
using Diaspora.Modules.Marketplace.Domain.Saved;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
// Financial has one of its own, which is what a member buys; this is Marketplace's record of it.
using PromotionKind = Diaspora.Modules.Marketplace.Domain.Enums.PromotionKind;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Marketplace's erasure and export: PR 5b of the erasure sequence, 22 Dec 2026.
/// <para>
/// A member can have bought, sold, or both, and the two leave differently. Somebody who bought takes everything with
/// them but the purchases, which are the sellers' records too. Somebody who sold leaves behind, closed and emptied,
/// whatever another member made an offer on, reserved or reviewed, because that member's own list has nothing else to
/// say what it was; and whoever was still waiting for an answer is told that nobody can give one. Every assertion
/// reads the tables through a fresh scope with the query filters off, so a row that is only marked deleted is still
/// seen, and every member is only the rows named for them, because the database is shared by everything in the
/// collection.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class MarketplacePrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Marketplace";
    private const string Market = ListingsTestDriver.Marketplace;
    private const string Closed = "The seller closed their account.";

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "things you bought", "listings other people made an offer on, reserved or reviewed", "your seller profile",
        "listings and a seller profile under review", "conversations about listings",
        "moderation notes you wrote about listings"
    ];

    /// <summary>What only the seller of these tests ever writes. None of it may be left on a page that was emptied.</summary>
    private static readonly string[] SellersOwnWords =
    [
        "Mensah", "5250 1234", "23052501234", "ama@example.com", "blue gate", "next door", "Quatre Bornes",
        "quatre-bornes", "Sodnac", "Raleigh", "AMA-7", "two-wheels", "-20.2653", "57.4791"
    ];

    public MarketplacePrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Buying ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_buying_leaves_only_what_they_bought_and_the_sellers_are_told()
    {
        var member = await PersonAsync();
        var kofi = await PersonAsync();
        var rival = await PersonAsync();
        var seller = await kofi.SellerAsync("Kofi's Cycles", kind: "Business");

        var road = await kofi.ItemAsync("Road bicycle");
        var child = await kofi.ItemAsync("Child's bicycle", quantity: 2);
        var folding = await kofi.ItemAsync("Folding bicycle", quantity: 3);
        var tandem = await kofi.ItemAsync("Tandem");

        // Somebody else at the same seller, whose offer and review are theirs to keep.
        var rivals = await rival.MakeOfferAsync(road, "I can come today.");
        await rival.ReviewSellerAsync(seller, await rival.BuyItemAsync(kofi, folding), 5, "Rides well.");

        // An offer still open, one turned down, something still to collect, and a purchase that began as an offer.
        await member.MakeOfferAsync(road);
        await kofi.SettleOfferAsync(await member.MakeOfferAsync(tandem), "Decline", "Too low.");
        await member.ReserveItemAsync(child);
        var agreed = await member.MakeOfferAsync(folding);
        var bought = (await kofi.SettleOfferAsync(agreed, "Accept")).GetProperty("reservationId").GetGuid();
        await kofi.UpdateReservationAsync(bought, "Acknowledge");
        await member.UpdateReservationAsync(bought, "Complete");
        await member.SaveItemAsync(road, "For Kojo's birthday");
        await member.ReviewSellerAsync(seller, bought, 2, "It squeaks.");
        await Factory.DrainOutboxAsync();

        (await ReadListingAsync(child)).Inventory.Available.Should().Be(1);
        (await ReadListingAsync(road)).Engagement.Should().Match<ListingEngagement>(row => row.OfferCount == 2 && row.SaveCount == 1);
        var rated = await ReadSellerAsync(seller);
        rated.ReviewSummary.Average.Should().Be(3.5);
        var stamp = rated.ModifiedBy;
        stamp.Should().NotBeNull("or the check on it below proves nothing");
        stamp.Should().NotContain(member.Id.ToString(), "a review changes the figures on the seller's row, and not who last wrote it");

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var told = await Factory.NoticesAsync(kofi.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("offers you made").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("reservations you made").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("things you bought").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("what you wrote about the things you bought").Should().Be(
            (ErasureOutcome.Anonymized, 2), "the offer it was agreed in, and where to meet");
        preview.Outcome("saved listings").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("reviews you wrote about sellers").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("your seller profile").Should().Be((ErasureOutcome.NothingHeld, 0));
        ShouldAlwaysSayWhy(preview);

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // One purchase and the offer it was agreed in are left, and nothing they wrote on either.
        var offer = (await OffersOfAsync(member.Id)).Should().ContainSingle().Subject;
        offer.Id.Value.Should().Be(agreed);
        offer.Terms.Message.Should().BeNull();
        offer.Terms.Amount.Should().Be(7_000m);
        offer.History.Should().OnlyContain(entry => entry.Message == null);
        var purchase = (await ReservationsOfAsync(member.Id)).Should().ContainSingle().Subject;
        purchase.Id.Value.Should().Be(bought);
        purchase.Status.Should().Be(ReservationStatus.Completed);
        purchase.AgreedAmount.Should().Be(7_000m);
        purchase.Window.Place.Should().BeNull();
        (await Factory.ReadAsync(db => db.Set<SavedListing>().CountAsync(row => row.UserId == UserId.From(member.Id)))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<SellerReview>().CountAsync(row => row.ReviewerId == UserId.From(member.Id)))).Should().Be(0);

        // The item is back on sale, the counts are settled, and nobody else lost anything.
        (await ReadListingAsync(child)).Should().Match<MarketplaceListing>(row =>
            row.Inventory.Available == 2 && row.Inventory.Reserved == 0 && row.Status == ListingStatus.Active);
        (await ReadListingAsync(road)).Engagement.Should().Match<ListingEngagement>(row => row.OfferCount == 1 && row.SaveCount == 0);
        (await ReadOfferAsync(rivals)).Should().Match<ListingOffer>(row => row.IsOpen && row.Terms.Message == "I can come today.");

        // The rating is what everybody else gave, and the row does not say whose leaving changed it.
        rated = await ReadSellerAsync(seller);
        rated.ReviewSummary.TotalReviews.Should().Be(1);
        rated.ReviewSummary.Average.Should().Be(5);
        rated.ModifiedBy.Should().Be(stamp);

        // The seller hears of what was still open, by the item and never by the buyer.
        await Factory.DrainOutboxAsync();

        (await Factory.NoticesAsync(kofi.Id)).Except(told).Select(notice => (notice.Title, notice.Body, notice.Route))
            .Should().BeEquivalentTo(
            [
                ("Offer withdrawn",
                    "A buyer has withdrawn their offer on \"Road bicycle\". You do not need to answer it.",
                    $"/marketplace/{road}"),
                ("Reservation cancelled",
                    "A buyer has cancelled their reservation of \"Child's bicycle\", so you no longer need to hold it for them.",
                    $"/marketplace/{child}")
            ]);

        // Their own record of the sale says as much as it did.
        var sales = Items(await kofi.GetAsync($"{Market}/reservations?side=Selling&activeOnly=false"));
        var sale = sales.Single(row => row.GetProperty("reservationId").GetGuid() == bought);
        sale.GetProperty("listingTitle").GetString().Should().Be("Folding bicycle");
        sale.GetProperty("agreedAmount").GetDecimal().Should().Be(7_000m);
        (await kofi.GetAsync($"{Market}/offers/{agreed}")).GetRawText().Should().Contain("Folding bicycle").And.NotContain("5712 9876");

        // Nothing those events reached wrote about the member, and a second run finds only the purchase.
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        await AgainAsync(member);
        (await ReadListingAsync(child)).Inventory.Available.Should().Be(2, "nothing is put back on sale twice");
    }

    // ── Selling ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_seller_leaves_and_whoever_dealt_with_them_is_told_and_can_still_open_it()
    {
        var member = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        var (cal, dee) = (await PersonAsync(), await PersonAsync());
        var stranger = await PersonAsync();
        var seller = await member.SellerAsync("Ama Mensah");

        // One of its photos is somebody else's upload, as any app could send.
        var notTheirs = await ListingsTestDriver.UploadAsync(stranger, "somebody else's.png");
        var road = await member.ItemAsync("Road bicycle", alsoShows: notTheirs);
        var child = await member.ItemAsync("Child's bicycle", quantity: 2);
        var folding = await member.ItemAsync("Folding bicycle");
        var tandem = await member.ItemAsync("Tandem");
        var unicycle = await member.ItemAsync("Unicycle", publish: false);

        // Ana waits for an answer and Ben to collect. Cal bought and wrote about it. Dee was turned down long since.
        var anas = await ana.MakeOfferAsync(road);
        var dees = await dee.MakeOfferAsync(road);
        await member.SettleOfferAsync(dees, "Decline", "My cousin wants it.");
        var bens = await ben.ReserveItemAsync(child);
        var cals = await cal.BuyItemAsync(member, folding);
        await cal.ReviewSellerAsync(seller, cals, 4, "It folds.");
        await ana.AskAboutItemAsync(road, "Is it still there?");

        // Nobody dealt with this one: it was saved, looked at and promoted.
        await ana.SaveItemAsync(tandem, "Maybe");
        await PromoteAsync(seller, tandem);
        var boosts = new[]
        {
            await Factory.BoostAsync(MonetizationSubjectType.MarketplaceListing, tandem, member.Id),
            await Factory.BoostAsync(MonetizationSubjectType.MarketplaceListing, road, member.Id)
        };
        await WithReviewAsync(seller, review => review.Respond("Thank you! Ring Ama any time.", DateTimeOffset.UtcNow));

        // Three checks: two refused, with the reviewer's sentence, and one still waiting for an answer.
        var checks = new { Seller = Guid.NewGuid(), Road = Guid.NewGuid(), Child = Guid.NewGuid() };
        await WithSellerAsync(seller, row => Refuse(row, member, checks.Seller));
        await WithItemAsync(road, row => Refuse(row, member, checks.Road));
        await WithItemAsync(child, row =>
            row.SubmitForVerification(DateTimeOffset.UtcNow, UserId.From(member.Id), checks.Child).IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();

        var photos = await PhotosAsync(road, child, folding, tandem, unicycle);
        photos.Should().HaveCount(6);
        var theirs = await Factory.FilesAsync(photos.Except([notTheirs]).ToArray());
        var somebodyElses = await Factory.FilesAsync(notTheirs);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var before = new Dictionary<Guid, List<MemberNotice>>();

        foreach (var person in new[] { ana, ben, cal, dee })
        {
            before[person.Id] = await Factory.NoticesAsync(person.Id);
        }

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("listings nobody else dealt with").Should().Be((ErasureOutcome.Deleted, 2), "the tandem and the draft");
        preview.Outcome("listings other people made an offer on, reserved or reviewed").Should().Be((ErasureOutcome.Retained, 3));
        preview.Outcome("figures and promotions of your listings").Should().Be((ErasureOutcome.Deleted, 6), "five and one");
        preview.Outcome("your seller profile").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("your details on that profile and those listings, and what you wrote to buyers").Should().Be(
            (ErasureOutcome.Anonymized, 7), "the profile, three listings, what Dee was told, and where Ben and Cal were to come");
        preview.Outcome("your replies to reviews").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("conversations about listings").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("offers you made").Should().Be((ErasureOutcome.NothingHeld, 0));
        ShouldAlwaysSayWhy(preview);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // Its last step. Until the account is closed, everything of theirs is out of sight whatever became of it.
        await Factory.EraseAccountAsync(member.Id);

        // What nobody dealt with is gone, with everything that hung off it.
        (await Factory.ReadAsync(db => db.Set<MarketplaceListing>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.SellerId == SellerProfileId.From(seller))
                .Select(row => row.Id)
                .ToListAsync()))
            .Select(id => id.Value).Should().BeEquivalentTo([road, child, folding]);
        (await CountAsync<ListingAnalytics>(row => row.SellerId == SellerProfileId.From(seller))).Should().Be(0);
        (await CountAsync<ListingPromotion>(row => row.SellerId == SellerProfileId.From(seller))).Should().Be(0);
        (await CountAsync<SavedListing>(row => row.ListingId == MarketplaceListingId.From(tandem))).Should().Be(0);
        (await Factory.StoredAsync(theirs)).Should().Be(0, "the photos went from everything, kept or not");
        (await PhotosAsync(road, child, folding)).Should().BeEmpty("nothing that stays may point at a file that is gone");
        (await Factory.StoredAsync(somebodyElses)).Should().Be(1, "a file somebody else uploaded is somebody else's, whatever a row says");

        // The profile is closed and says nothing about who it was.
        var closed = await ReadSellerAsync(seller);
        closed.Status.Should().Be(SellerStatus.Closed);
        closed.Identity.DisplayName.Should().Be("Deleted member");
        closed.Slug.Value.Should().Be($"deleted-{seller:N}");
        closed.Contact.Should().Be(SellerContact.InAppOnly);
        closed.ReviewSummary.TotalReviews.Should().Be(1);
        (await stranger.Client.GetAsync($"{Market}/sellers/{seller}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Everybody who dealt with one can still open it: a title and a price. Nobody else can.
        foreach (var (reader, item, title) in new[]
                 {
                     (ana, road, "Road bicycle"), (dee, road, "Road bicycle"), (ben, child, "Child's bicycle"),
                     (cal, folding, "Folding bicycle")
                 })
        {
            var page = await reader.GetAsync($"{Market}/listings/{item}");
            page.GetProperty("title").GetString().Should().Be(title);
            page.GetProperty("price").GetProperty("amount").GetDecimal().Should().Be(7_500m);
            page.GetProperty("status").GetString().Should().Be("Archived");
            page.GetProperty("description").GetString().Should().Be(Closed);
            page.GetProperty("seller").GetProperty("displayName").GetString().Should().Be("Deleted member");
            page.GetProperty("media").GetArrayLength().Should().Be(0);
            page.GetRawText().Should().NotContainAny(SellersOwnWords);

            (await stranger.Client.GetAsync($"{Market}/listings/{item}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await ana.PostAsync($"{Market}/listings/{road}/offers", new { amount = 7_000m, currency = "MUR" })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "opening it is all that is left to do");

        // Their own lists still say what for, and why it ended.
        var offer = Items(await ana.GetAsync($"{Market}/offers?side=Buying&openOnly=false")).Should().ContainSingle().Subject;
        offer.GetProperty("listingTitle").GetString().Should().Be("Road bicycle");
        offer.GetProperty("status").GetString().Should().Be("Withdrawn");
        (await ana.GetAsync($"{Market}/offers/{anas}")).GetProperty("settlementReason").GetString().Should().Be(Closed);
        (await dee.GetAsync($"{Market}/offers/{dees}")).GetRawText().Should().Contain("Road bicycle").And.NotContain("cousin");

        var reservation = Items(await ben.GetAsync($"{Market}/reservations?side=Buying&activeOnly=false")).Should().ContainSingle().Subject;
        reservation.GetProperty("reservationId").GetGuid().Should().Be(bens);
        reservation.GetProperty("listingTitle").GetString().Should().Be("Child's bicycle");
        reservation.GetProperty("status").GetString().Should().Be("Cancelled");
        reservation.GetProperty("closureReason").GetString().Should().Be(Closed);
        reservation.GetRawText().Should().NotContain("Flamboyants", "where they were to meet may be either one's door");

        var purchase = Items(await cal.GetAsync($"{Market}/reservations?side=Buying&activeOnly=false")).Should().ContainSingle().Subject;
        purchase.GetProperty("listingTitle").GetString().Should().Be("Folding bicycle");
        purchase.GetProperty("status").GetString().Should().Be("Completed");

        // What Cal wrote is Cal's. The answer to it was the seller's.
        var review = await Factory.ReadAsync(db => db.Set<SellerReview>().AsNoTracking()
            .SingleAsync(row => row.SellerId == SellerProfileId.From(seller)));
        review.Body.Should().Be("It folds.");
        review.Response.Should().BeNull();

        // Told once each, by the item and never by the seller. Those who were not waiting for anything were not.
        await Factory.DrainOutboxAsync();

        (await Factory.NoticesAsync(ana.Id)).Except(before[ana.Id]).Should().ContainSingle()
            .Which.Should().Match<MemberNotice>(notice =>
                notice.Title == "Your offer has ended"
                && notice.Body == "The seller of \"Road bicycle\" has closed their account, so your offer on it has ended. "
                    + "It was not a decision about you."
                && notice.Route == $"/marketplace/{road}");
        (await Factory.NoticesAsync(ben.Id)).Except(before[ben.Id]).Should().ContainSingle()
            .Which.Should().Match<MemberNotice>(notice =>
                notice.Title == "Your reservation has ended"
                && notice.Body == "The seller of \"Child's bicycle\" has closed their account, so your reservation of it has ended. "
                    + "It was not a decision about you."
                && notice.Route == $"/marketplace/{child}");
        (await Factory.NoticesAsync(cal.Id)).Should().Equal(before[cal.Id]);
        (await Factory.NoticesAsync(dee.Id)).Should().Equal(before[dee.Id]);

        foreach (var boost in boosts)
        {
            (await Factory.PlacementStatusAsync(boost)).Should().Be(
                PlacementStatus.Cancelled, "nobody is served by paid advertising for what cannot be bought");
        }

        // The reviewer's sentences went with the rest, and an answer that comes late has nothing to answer.
        await Factory.PublishFactsAsync(
            Approved(checks.Seller, member), Approved(checks.Road, member), Approved(checks.Child, member));
        await Factory.DrainOutboxAsync();

        (await ReadSellerAsync(seller)).TrustMark.Should().Be(ListingTrustMark.None);
        (await ReadListingAsync(road)).TrustMark.Should().Be(ListingTrustMark.None);
        (await ReadListingAsync(child)).TrustMark.Should().Be(ListingTrustMark.None);

        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        var again = await AgainAsync(member);
        again.Outcome("listings other people made an offer on, reserved or reviewed").Should().Be((ErasureOutcome.Retained, 3));
        again.Outcome("your seller profile").Should().Be((ErasureOutcome.Retained, 1));
    }

    /// <summary>
    /// Asked of the kind and never of the seller type, which calls a person with a page in the directory a store.
    /// </summary>
    [Fact]
    public async Task A_business_keeps_its_name_and_nothing_that_reaches_its_owner()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var seller = await member.SellerAsync("Sodnac Cycles", kind: "Business");
        var road = await member.ItemAsync("Road bicycle");
        await ana.MakeOfferAsync(road);
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var closed = await ReadSellerAsync(seller);
        closed.Status.Should().Be(SellerStatus.Closed);
        closed.Identity.DisplayName.Should().Be("Sodnac Cycles");
        closed.Identity.LegalName.Should().BeNull();
        closed.Identity.RegistrationNumber.Should().BeNull();
        closed.Identity.Bio.Should().BeNull();
        closed.Contact.Should().Be(SellerContact.InAppOnly);
        closed.Slug.Value.Should().Be($"deleted-{seller:N}");

        (await ana.GetAsync($"{Market}/listings/{road}")).GetProperty("seller").GetProperty("displayName").GetString()
            .Should().Be("Sodnac Cycles");

        await AgainAsync(member);
    }

    /// <summary>
    /// The answer to a check, being written down while the account goes. The page it read is not the page that is there
    /// when it saves, so the save is refused; it is delivered again, and by then no page asked for it (see above).
    /// </summary>
    [Fact]
    public async Task An_approval_that_was_being_written_down_meanwhile_is_refused()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var seller = await member.SellerAsync("Ama Adjei");
        var road = await member.ItemAsync("Road bicycle");
        await ana.MakeOfferAsync(road);

        var checks = new { Seller = Guid.NewGuid(), Road = Guid.NewGuid() };
        await WithSellerAsync(seller, row =>
            row.SubmitForVerification(DateTimeOffset.UtcNow, UserId.From(member.Id), checks.Seller).IsSuccess.Should().BeTrue());
        await WithItemAsync(road, row =>
            row.SubmitForVerification(DateTimeOffset.UtcNow, UserId.From(member.Id), checks.Road).IsSuccess.Should().BeTrue());

        // Off the market before its seller goes. Closing one that is still for sale refuses a late answer by itself,
        // and here nothing does but emptying the page.
        await ListingsTestDriver.DataAsync(await member.PostAsync($"{Market}/listings/{road}/archive", new { reason = "Not selling now." }));
        await Factory.DrainOutboxAsync();

        using var first = Factory.Services.CreateScope();
        using var second = Factory.Services.CreateScope();
        var sellers = first.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var items = second.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var readSeller = await sellers.Set<SellerProfile>().SingleAsync(row => row.Id == SellerProfileId.From(seller));
        var readItem = await items.Set<MarketplaceListing>().SingleAsync(row => row.Id == MarketplaceListingId.From(road));

        await Factory.EraseModuleAsync(Module, member.Id);

        var now = DateTimeOffset.UtcNow;
        readSeller.ApplyVerificationDecision(ListingVerificationState.Verified, checks.Seller, "Organization", reason: null, now)
            .IsSuccess.Should().BeTrue();
        readItem.ApplyVerificationDecision(ListingVerificationState.Verified, checks.Road, "Organization", reason: null, now)
            .IsSuccess.Should().BeTrue();

        foreach (var late in new[] { sellers, items })
        {
            var saving = () => late.SaveChangesAsync();
            await saving.Should().ThrowAsync<ConcurrencyConflictException>("the page has changed since it was read");
        }

        (await ReadSellerAsync(seller)).Should().Match<SellerProfile>(row =>
            row.TrustMark == ListingTrustMark.None && row.Slug.Value == $"deleted-{seller:N}");
        (await ReadListingAsync(road)).Should().Match<MarketplaceListing>(row =>
            row.TrustMark == ListingTrustMark.None && row.Slug.Value == $"closed-{road:N}");
    }

    // ── What is kept as it is ────────────────────────────────────────────────────────────────

    /// <summary>
    /// One taken down for review waits for the answer, and so does whoever sells it. One removed for good has had
    /// its answer, and goes like any other.
    /// </summary>
    [Fact]
    public async Task What_a_moderator_is_looking_at_is_closed_to_buyers_and_otherwise_left()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var seller = await member.SellerAsync("Ama Mensah");

        var hidden = await member.ItemAsync("Road bicycle");
        var anas = await ana.MakeOfferAsync(hidden);
        var removed = await member.ItemAsync("Tandem");
        var untouched = await member.ItemAsync("Unicycle");
        await WithItemAsync(hidden, row =>
            row.Hide("Asks buyers for a deposit.", UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await WithItemAsync(removed, row =>
            row.Suspend("Reported stolen.", UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();
        var evidence = await Factory.FilesAsync([.. await PhotosAsync(hidden)]);
        var told = await Factory.NoticesAsync(ana.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("listings and a seller profile under review").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("listings nobody else dealt with").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("your seller profile").Should().Be((ErasureOutcome.NothingHeld, 0), "it is counted with what is under review");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var kept = await ReadListingAsync(hidden);
        kept.Status.Should().Be(ListingStatus.Archived, "nobody is left to answer");
        kept.ModerationState.Should().Be(ListingModerationState.Hidden);
        kept.Description.Body.Should().Contain("Ring Ama");
        kept.Latitude.Should().NotBeNull();

        // Media is asked next, and leaves a photo that is on something. This one still is.
        await Factory.EraseModuleAsync("Media", member.Id);
        (await Factory.FilesAsync([.. await PhotosAsync(hidden)])).Should().Equal(evidence);
        (await Factory.StoredAsync(evidence)).Should().Be(1);

        var closed = await ReadSellerAsync(seller);
        closed.Status.Should().Be(SellerStatus.Closed);
        closed.Contact.Phone.Should().Be("+23052501234", "how to reach them may be what the review is about");
        (await CountAsync<MarketplaceListing>(row =>
            row.Id == MarketplaceListingId.From(removed) || row.Id == MarketplaceListingId.From(untouched))).Should().Be(0);

        // Ana still hears that nobody will answer; what a moderator took down does not open for her.
        (await ReadOfferAsync(anas)).Status.Should().Be(OfferStatus.Withdrawn);
        await Factory.DrainOutboxAsync();
        (await Factory.NoticesAsync(ana.Id)).Except(told).Should().ContainSingle().Which.Title.Should().Be("Your offer has ended");
        (await ana.Client.GetAsync($"{Market}/listings/{hidden}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await AgainAsync(member);
    }

    /// <summary>
    /// One member may report a listing once, and a unique index says so: two erased members who reported the same
    /// one must not become the same nobody.
    /// </summary>
    [Fact]
    public async Task A_report_stays_word_for_word_and_no_longer_says_whose_it_is()
    {
        var (first, second) = (await PersonAsync(), await PersonAsync());
        var kofi = await PersonAsync();
        await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var road = await kofi.ItemAsync("Road bicycle");
        var listing = MarketplaceListingId.From(road);

        await first.ReportItemAsync(road, "He asked me for a £50 deposit.");
        await second.ReportItemAsync(road, "Asked for a deposit.");

        var preview = await Factory.PreviewModuleAsync(Module, first.Id);
        preview.Outcome("listing reports you filed").Should().Be((ErasureOutcome.Retained, 1));
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, first.Id));
        await Factory.EraseModuleAsync(Module, second.Id);

        var reports = await Factory.ReadAsync(db => db.Set<ListingReport>().AsNoTracking()
            .Where(row => row.ListingId == listing)
            .ToListAsync());

        reports.Select(row => row.Detail).Should().BeEquivalentTo("He asked me for a £50 deposit.", "Asked for a deposit.");
        reports.Should().OnlyContain(row => row.IsReporterForgotten && row.IsOpen);
        reports.Select(row => $"{row.CreatedBy} {row.ModifiedBy}").Should().NotContain(stamps =>
            stamps.Contains(first.Id.ToString()) || stamps.Contains(second.Id.ToString()));

        (await Factory.EraseModuleAsync(Module, first.Id)).ShouldHoldNothing();

        // The decision comes afterwards. It answers all three, and announces the one that somebody still filed.
        var living = await PersonAsync();
        await living.ReportItemAsync(road, "Asked me for a deposit as well.");
        var ids = await Factory.ReadAsync(db => db.Set<ListingReport>().AsNoTracking()
            .Where(row => row.ListingId == listing)
            .Select(row => row.Id)
            .ToListAsync());

        await Factory.PublishFactsAsync(new ModerationActionTakenIntegrationEvent
        {
            CaseId = Guid.NewGuid(),
            DecisionId = Guid.NewGuid(),
            ContentType = ModerationContentTypes.MarketplaceListing,
            ContentId = road,
            Area = "marketplace",
            OwnerUserId = kofi.Id,
            Outcome = "Remove",
            ReasonCode = "AsksForDeposits",
            ReasonLabel = "Asks for deposits",
            Note = "Asked three people for a deposit.",
            DecidedByUserId = Guid.NewGuid(),
            ModuleReportIds = ids.Select(id => id.Value).ToList(),
            TakenAt = DateTimeOffset.UtcNow
        });
        await Factory.DrainOutboxAsync();

        (await Factory.ReadAsync(db => db.Set<ListingReport>().AsNoTracking()
                .Where(row => row.ListingId == listing)
                .ToListAsync()))
            .Should().HaveCount(3).And.OnlyContain(row => row.Status == ListingReportStatus.Actioned);
        (await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
                .Where(row => row.EventType.Contains("ContentReportUpheld") && row.Payload.Contains(road.ToString()))
                .Select(row => row.Payload)
                .ToListAsync()))
            .Should().ContainSingle("whoever filed one is paid for it, and nobody is paid for the other two")
            .Which.Should().Contain(living.Id.ToString());
    }

    // ── Outside an erasure ───────────────────────────────────────────────────────────────────

    /// <summary>Every ending, and not only an erasure's: the side that did not cause it hears, once.</summary>
    [Fact]
    public async Task What_ends_between_two_people_reaches_the_one_who_did_not_end_it()
    {
        var kofi = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var road = await kofi.ItemAsync("Road bicycle");
        var child = await kofi.ItemAsync("Child's bicycle", quantity: 2);
        var tandem = await kofi.ItemAsync("Tandem");
        var folding = await kofi.ItemAsync("Folding bicycle");

        var takenBack = await ana.MakeOfferAsync(road);
        var refused = await ben.MakeOfferAsync(road);
        var anas = await ana.ReserveItemAsync(child);
        var bens = await ben.ReserveItemAsync(child);
        await ana.MakeOfferAsync(tandem);
        await ben.MakeOfferAsync(tandem);
        var (kofis, sellersOwn) = (await ana.MakeOfferAsync(folding), "I will keep it after all.");
        await Factory.DrainOutboxAsync();
        var told = (Kofi: await Factory.NoticesAsync(kofi.Id), Ana: await Factory.NoticesAsync(ana.Id), Ben: await Factory.NoticesAsync(ben.Id));

        await ana.SettleOfferAsync(takenBack, "Withdraw", "Found one nearer.");
        await kofi.SettleOfferAsync(refused, "Decline", "Too low.");
        await kofi.SettleOfferAsync(kofis, "Withdraw", sellersOwn);
        await kofi.UpdateReservationAsync(anas, "Cancel", "The saddle broke.");
        await ben.UpdateReservationAsync(bens, "Cancel");
        await ListingsTestDriver.DataAsync(await kofi.PostAsync($"{Market}/listings/{tandem}/sold", new { quantity = 1 }));
        await Factory.DrainOutboxAsync();

        (await Factory.NoticesAsync(kofi.Id)).Except(told.Kofi).Select(notice => notice.Body).Should().BeEquivalentTo(
            "A buyer has withdrawn their offer on \"Road bicycle\". You do not need to answer it.",
            "A buyer has cancelled their reservation of \"Child's bicycle\", so you no longer need to hold it for them.");
        (await Factory.NoticesAsync(ana.Id)).Except(told.Ana).Select(notice => notice.Body).Should().BeEquivalentTo(
            "The seller has cancelled your reservation of \"Child's bicycle\", so there is nothing to collect.",
            "\"Tandem\" has sold to somebody else, so your offer on it has ended.");
        (await Factory.NoticesAsync(ben.Id)).Except(told.Ben).Select(notice => notice.Body).Should().Equal(
            "\"Tandem\" has sold to somebody else, so your offer on it has ended.");

        (await ReadOfferAsync(refused)).SettlementReason.Should().Be("Too low.", "Ben reads that on their own list, as before");
    }

    /// <summary>The outbox delivers at least once: what a second delivery of the same fact may write is nothing.</summary>
    [Fact]
    public async Task The_same_ending_delivered_twice_tells_somebody_once()
    {
        var kofi = await PersonAsync();
        var ana = await PersonAsync();

        var offer = new OfferRejectedIntegrationEvent
        {
            OfferId = Guid.NewGuid(),
            ListingId = Guid.NewGuid(),
            SellerId = Guid.NewGuid(),
            BuyerUserId = ana.Id,
            Status = "Withdrawn",
            CurrencyCode = "MUR",
            SettledBy = ana.Id,
            SettledAt = DateTimeOffset.UtcNow,
            SellerUserId = kofi.Id,
            ListingTitle = "Road bicycle"
        };
        var reservation = new ReservationCancelledIntegrationEvent
        {
            ReservationId = Guid.NewGuid(),
            ListingId = offer.ListingId,
            SellerId = offer.SellerId,
            BuyerUserId = ana.Id,
            Quantity = 1,
            RemainingQuantity = 1,
            WasExpired = false,
            CancelledBy = kofi.Id,
            CancelledAt = DateTimeOffset.UtcNow,
            SellerUserId = kofi.Id,
            ListingTitle = "Road bicycle"
        };

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await Factory.DeliverAsync(offer);
            await Factory.DeliverAsync(reservation);
        }

        (await Factory.NoticesAsync(kofi.Id)).Where(notice => notice.TemplateKey.StartsWith("marketplace.", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Title.Should().Be("Offer withdrawn");
        (await Factory.NoticesAsync(ana.Id)).Where(notice => notice.TemplateKey.StartsWith("marketplace.", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Title.Should().Be("Reservation cancelled");
    }

    /// <summary>
    /// A seller who only tidied up: their buyers' lists opened on "not found" for that as well. Opening it is all
    /// that comes back.
    /// </summary>
    [Fact]
    public async Task An_archived_listing_opens_for_whoever_made_an_offer_on_it_or_reserved_it()
    {
        var kofi = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        var stranger = await PersonAsync();
        await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var road = await kofi.ItemAsync("Road bicycle", quantity: 2);

        var refused = await ana.MakeOfferAsync(road);
        await kofi.SettleOfferAsync(refused, "Decline");
        await ben.BuyItemAsync(kofi, road);
        await ListingsTestDriver.DataAsync(await kofi.PostAsync($"{Market}/listings/{road}/archive", new { reason = "Not selling now." }));

        foreach (var buyer in new[] { ana, ben })
        {
            var page = await buyer.GetAsync($"{Market}/listings/{road}");
            page.GetProperty("title").GetString().Should().Be("Road bicycle");
            page.GetProperty("acceptsOffers").GetBoolean().Should().BeFalse();
            page.GetProperty("acceptsReservations").GetBoolean().Should().BeFalse();
        }

        foreach (var reader in new[] { stranger.Client, Factory.CreateClient() })
        {
            (await reader.GetAsync($"{Market}/listings/{road}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await ana.PostAsync($"{Market}/listings/{road}/reservations", new { quantity = 1 })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        // Taken down is another matter: that is a decision about the listing, and it holds for everybody.
        await WithItemAsync(road, row => row.Hide("Under review.", UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        (await ana.Client.GetAsync($"{Market}/listings/{road}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    // ── The export ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Export_gives_back_both_sides_of_a_deal_and_only_their_own_words()
    {
        var member = await PersonAsync();
        var kofi = await PersonAsync();
        var ana = await PersonAsync();

        // Buying, from somebody else.
        var kofis = await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var tandem = await kofi.ItemAsync("Tandem", quantity: 2);
        var made = await member.MakeOfferAsync(tandem, "Would you take this for the tandem?");
        await ListingsTestDriver.DataAsync(await kofi.PostAsync(
            $"{Market}/offers/{made}/counter", new { amount = 7_200m, message = "It has new tyres." }));
        await member.SettleOfferAsync(made, "Decline", "Over my budget.");
        var purchase = await member.BuyItemAsync(kofi, tandem);
        await member.ReviewSellerAsync(kofis, purchase, 3, "Late, but fine.");
        await member.SaveItemAsync(tandem, "For two of us");
        await member.AskAboutItemAsync(tandem, "Does it come with a pump?");
        await member.ReportItemAsync(tandem, "The frame number was filed off.");

        // Selling, to somebody else.
        await member.SellerAsync("Ama Mensah");
        var road = await member.ItemAsync("Road bicycle", quantity: 2);
        var received = await ana.MakeOfferAsync(road, "I am a student, please.");
        await member.SettleOfferAsync(received, "Decline", "My cousin wants it.");
        await ana.ReserveItemAsync(road);
        await WithItemAsync(road, row => Refuse(row, member, Guid.NewGuid()));
        await Factory.DrainOutboxAsync();

        var sections = await Factory.ExportModuleAsync(Module, member.Id);

        var seller = sections.Records("seller profile").Should().ContainSingle().Subject;
        Fields(seller, "name", "phone", "registrationNumber").Should().Equal("Ama Mensah", "+23052501234", "MU-123456");

        var listing = sections.Records("your listings").Should().ContainSingle().Subject;
        listing["title"].Should().Be("Road bicycle");
        listing["lowestOfferYouWouldTake"].Should().Be(6_000m);
        Fields(listing, "latitude", "longitude").Should().Equal(-20.2653, 57.4791);
        Fields(listing, "verification", "verificationReason").Should().Equal("Rejected", "The papers have been altered.");

        // Every step of a negotiation, and whose each was; the words are only their own.
        var offer = sections.Records("offers you made").Should().ContainSingle().Subject;
        Fields(offer, "listing", "status", "yourReason").Should().Equal("Tandem", "Rejected", "Over my budget.");
        ((IEnumerable<Dictionary<string, object?>>)offer["steps"]!).Select(step => (step["by"], step["step"], step["yourMessage"]))
            .Should().Equal(
                ("you", "Offered", "Would you take this for the tandem?"),
                ("the other side", "Countered", null),
                ("you", "Rejected", null));

        var given = sections.Records("offers on your listings").Should().ContainSingle().Subject;
        Fields(given, "listing", "yourReason").Should().Equal("Road bicycle", "My cousin wants it.");

        (sections.Records("reservations you made").Should().ContainSingle().Which)["listing"].Should().Be("Tandem");
        (sections.Records("reservations of your listings").Should().ContainSingle().Which)["listing"].Should().Be("Road bicycle");
        (sections.Records("saved listings").Should().ContainSingle().Which)["note"].Should().Be("For two of us");
        (sections.Records("reviews you wrote about sellers").Should().ContainSingle().Which)["review"].Should().Be("Late, but fine.");
        var asked = sections.Records("conversations about listings").Should().ContainSingle().Subject;
        Fields(asked, "youWereThe", "yourFirstMessage").Should().Equal("buyer", "Does it come with a pump?");
        (sections.Records("listing reports you filed").Should().ContainSingle().Which)["detail"].Should().Be("The frame number was filed off.");

        sections.Where(section => section.WithheldReason != null).Select(section => section.DataSet).Should().Equal(
            "where you agreed to meet",
            "moderation notes on your listings",
            "report counts and moderation state of your listings",
            "moderators' notes on the reports you filed");

        // Neither what the others wrote, nor where they live, nor who they are.
        sections.AllValues().Should().NotContain(value =>
            value.Contains("new tyres", StringComparison.Ordinal)
            || value.Contains("student", StringComparison.Ordinal)
            || value.Contains("Flamboyants", StringComparison.Ordinal)
            || value.Contains("Kofi", StringComparison.Ordinal)
            || value.Contains(kofi.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(ana.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("moderation", StringComparison.OrdinalIgnoreCase)
            || key.Contains("resolution", StringComparison.OrdinalIgnoreCase)
            || key.Contains("place", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reportCount", StringComparison.OrdinalIgnoreCase));

        (await Factory.ExportAccountAsync(member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// What an erasure clears is gone for good, so whoever it was about must have been able to take it along. Every
    /// field that changes is held against the download, and the ones that are not in it are named here with the reason.
    /// </summary>
    [Fact]
    public async Task Whatever_is_cleared_was_in_the_download()
    {
        var member = await PersonAsync();
        var (kofi, ana, ben) = (await PersonAsync(), await PersonAsync(), await PersonAsync());

        // A profile and a listing with something in every field, and what they answered to people who wanted it.
        var seller = await member.SellerAsync("Ama Mensah", logo: await ListingsTestDriver.UploadAsync(member, "Shop front.png"));
        var road = await member.ItemAsync("Road bicycle", quantity: 3);
        await WithItemAsync(road, listing =>
        {
            listing.AddProviderReference(Guid.NewGuid(), "repairs", "Ask for the one with the beard.").IsSuccess.Should().BeTrue();
            listing.AddGuideReference(Guid.NewGuid(), "How I clean a chain").IsSuccess.Should().BeTrue();
            Refuse(listing, member, Guid.NewGuid());
        });
        await WithSellerAsync(seller, row => Refuse(row, member, Guid.NewGuid()));
        var answered = await ana.MakeOfferAsync(road);
        await ListingsTestDriver.DataAsync(await member.PostAsync(
            $"{Market}/offers/{answered}/counter", new { amount = 7_400m, message = "It has new tyres." }));
        var refused = await ben.MakeOfferAsync(road);
        await member.SettleOfferAsync(refused, "Decline", "My cousin wants it.");
        var reservation = await ben.ReserveItemAsync(road);
        await member.UpdateReservationAsync(reservation, "Cancel", "I need it myself after all.");
        await ben.ReviewSellerAsync(seller, await ben.BuyItemAsync(member, road), 4, "It rides well.");
        await WithReviewAsync(seller, review => review.Respond("Thank you! Ring Ama any time.", DateTimeOffset.UtcNow));

        // And something they bought themselves, which its seller keeps.
        await kofi.SellerAsync("Kofi's Cycles", kind: "Business");
        var purchase = await member.BuyItemAsync(kofi, await kofi.ItemAsync("Tandem"));
        await Factory.DrainOutboxAsync();

        var given = (await Factory.ExportModuleAsync(Module, member.Id)).AllValues().ToHashSet(StringComparer.Ordinal);
        var before = await HeldAsync();
        await Factory.EraseModuleAsync(Module, member.Id);
        var after = await HeldAsync();

        var cleared = before.Where(field => after.GetValueOrDefault(field.Key) != field.Value).ToList();
        cleared.Should().HaveCountGreaterThan(40, "or this has looked at nothing");

        // The number Trust files a check under, which says nothing; and where two people were to meet, which may be the
        // other one's door. The download says that it leaves the second out, and why.
        cleared.Where(field => !given.Contains(field.Value)).Select(field => field.Key).Should().BeEquivalentTo(
            "SellerProfile.TrustMark.VerificationId", "MarketplaceListing.TrustMark.VerificationId",
            "Cancelled: ListingReservation.Window.Place", "Bought: ListingReservation.Window.Place");

        async Task<Dictionary<string, string>> HeldAsync()
        {
            Dictionary<string, string>[] rows =
            [
                await Factory.FieldsAsync<SellerProfile>(row => row.Id == SellerProfileId.From(seller)),
                await Factory.FieldsAsync<MarketplaceListing>(row => row.Id == MarketplaceListingId.From(road)),
                Named("Answered", await Factory.FieldsAsync<ListingOffer>(row => row.Id == ListingOfferId.From(answered))),
                Named("Refused", await Factory.FieldsAsync<ListingOffer>(row => row.Id == ListingOfferId.From(refused))),
                await Factory.FieldsAsync<SellerReview>(row => row.SellerId == SellerProfileId.From(seller)),
                Named("Cancelled", await Factory.FieldsAsync<ListingReservation>(row => row.Id == ListingReservationId.From(reservation))),
                Named("Bought", await Factory.FieldsAsync<ListingReservation>(row => row.Id == ListingReservationId.From(purchase)))
            ];

            return rows.SelectMany(fields => fields).ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        }

        static Dictionary<string, string> Named(string which, Dictionary<string, string> fields) =>
            fields.ToDictionary(field => $"{which}: {field.Key}", field => field.Value, StringComparer.Ordinal);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    /// <summary>A second run: everything it can still do is done, and what it keeps it reports as it did.</summary>
    private async Task<IReadOnlyList<ErasureResult>> AgainAsync(ListingPerson member)
    {
        var again = await Factory.EraseModuleAsync(Module, member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();

        return again;
    }

    private static void ShouldAlwaysSayWhy(IReadOnlyList<ErasureResult> preview) =>
        preview.Should().OnlyContain(
            result => result.Outcome != ErasureOutcome.Retained || !string.IsNullOrWhiteSpace(result.Reason),
            "whatever is kept says why");

    private static VerificationApprovedIntegrationEvent Approved(Guid verification, ListingPerson asker) => new()
    {
        VerificationId = verification,
        UserId = asker.Id,
        VerificationType = "Organization",
        Partial = false,
        ApprovedAt = DateTimeOffset.UtcNow.AddMinutes(1)
    };

    private static void Refuse(SellerProfile seller, ListingPerson asker, Guid verification)
    {
        var now = DateTimeOffset.UtcNow;

        seller.SubmitForVerification(now, UserId.From(asker.Id), verification).IsSuccess.Should().BeTrue();
        seller.ApplyVerificationDecision(
                ListingVerificationState.Rejected, verification, badge: null, "The certificate has been altered.", now)
            .IsSuccess.Should().BeTrue();
    }

    private static void Refuse(MarketplaceListing listing, ListingPerson asker, Guid verification)
    {
        var now = DateTimeOffset.UtcNow;

        listing.SubmitForVerification(now, UserId.From(asker.Id), verification).IsSuccess.Should().BeTrue();
        listing.ApplyVerificationDecision(
                ListingVerificationState.Rejected, verification, badge: null, "The papers have been altered.", now)
            .IsSuccess.Should().BeTrue();
    }

    private Task PromoteAsync(Guid seller, Guid item) =>
        Factory.ChangeAsync(db =>
        {
            var now = DateTimeOffset.UtcNow;

            db.Add(ListingPromotion.Start(
                ListingPromotionId.From(Guid.NewGuid()),
                MarketplaceListingId.From(item),
                SellerProfileId.From(seller),
                PromotionKind.Featured,
                now,
                now.AddDays(7),
                now).Value);

            return Task.CompletedTask;
        });

    private Task WithSellerAsync(Guid id, Action<SellerProfile> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<SellerProfile>().SingleAsync(row => row.Id == SellerProfileId.From(id))));

    private Task WithItemAsync(Guid id, Action<MarketplaceListing> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<MarketplaceListing>().SingleAsync(row => row.Id == MarketplaceListingId.From(id))));

    private Task WithReviewAsync(Guid seller, Action<SellerReview> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<SellerReview>().SingleAsync(row => row.SellerId == SellerProfileId.From(seller))));

    private Task<MarketplaceListing> ReadListingAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<MarketplaceListing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == MarketplaceListingId.From(id)));

    private Task<SellerProfile> ReadSellerAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<SellerProfile>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(row => row.Id == SellerProfileId.From(id)));

    private Task<ListingOffer> ReadOfferAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<ListingOffer>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == ListingOfferId.From(id)));

    private Task<List<ListingOffer>> OffersOfAsync(Guid buyer) =>
        Factory.ReadAsync(db => db.Set<ListingOffer>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .Where(row => row.BuyerUserId == UserId.From(buyer))
            .ToListAsync());

    private Task<List<ListingReservation>> ReservationsOfAsync(Guid buyer) =>
        Factory.ReadAsync(db => db.Set<ListingReservation>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .Where(row => row.BuyerUserId == UserId.From(buyer))
            .ToListAsync());

    private Task<int> CountAsync<TRow>(Expression<Func<TRow, bool>> which)
        where TRow : class =>
        Factory.ReadAsync(db => db.Set<TRow>().IgnoreQueryFilters().CountAsync(which));

    /// <summary>The uploads some listings show, whoever uploaded them.</summary>
    private async Task<List<Guid>> PhotosAsync(params Guid[] items)
    {
        var photos = new List<Guid>();

        foreach (var item in items)
        {
            photos.AddRange((await ReadListingAsync(item)).MediaReferences.Select(photo => photo.MediaId));
        }

        return photos;
    }

    private static List<JsonElement> Items(JsonElement page) => [.. page.GetProperty("items").EnumerateArray()];

    /// <summary>Some of what one record in an export says, in the order it is asked for.</summary>
    private static object?[] Fields(IReadOnlyDictionary<string, object?> record, params string[] names) =>
        [.. names.Select(name => record[name])];
}
