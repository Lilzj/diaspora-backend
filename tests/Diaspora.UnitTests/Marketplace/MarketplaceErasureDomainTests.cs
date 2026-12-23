using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Reports;
using Diaspora.Modules.Marketplace.Domain.Reviews;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>
/// What an erasure asks of the Marketplace aggregates (22 Dec 2026, PR 5b): what each forgets and what it keeps, that
/// a second time finds nothing left to forget, and what its endings say to whoever has to be told.
/// </summary>
public sealed class MarketplaceErasureDomainTests
{
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = MarketplaceFixtures.Now;

    // ── The offer ────────────────────────────────────────────────────────────────────────────

    /// <summary>All of them are the seller's side taking it back. What a buyer is told depends on which.</summary>
    [Theory]
    [InlineData("sale")]
    [InlineData("seller closed")]
    [InlineData("seller's own")]
    public void An_offer_says_why_the_sellers_side_took_it_back(string ending)
    {
        var seller = MarketplaceFixtures.NewUserId();
        var offer = MarketplaceFixtures.Offer(sellerUserId: seller);

        (ending switch
        {
            "sale" => offer.EndWithSale(Now, Guid.NewGuid()),
            "seller closed" => offer.EndWithSeller(MarketplaceListing.ForgottenDescription, Now, Guid.NewGuid()),
            _ => offer.Withdraw(seller, "I will keep it.", Now, Guid.NewGuid())
        }).IsSuccess.Should().BeTrue();

        offer.Status.Should().Be(OfferStatus.Withdrawn);
        offer.IsOpen.Should().BeFalse();

        var said = Raised<OfferSettledDomainEvent>(offer.DomainEvents);
        said.ItemSold.Should().Be(ending == "sale");
        said.SellerClosed.Should().Be(ending == "seller closed");
        said.SettledBy.Should().Be(
            ending == "seller closed" ? null : seller, "nobody took it back when the seller left");
        offer.History[^1].Party.Should().Be(OfferParty.Seller);
    }

    [Fact]
    public void An_offer_that_is_over_cannot_end_a_second_time()
    {
        var offer = MarketplaceFixtures.Offer();
        offer.EndWithSale(Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        var said = offer.DomainEvents.Count;

        offer.EndWithSeller(MarketplaceListing.ForgottenDescription, Now, Guid.NewGuid()).IsFailure.Should().BeTrue();
        offer.EndWithSale(Now, Guid.NewGuid()).IsFailure.Should().BeTrue();

        offer.DomainEvents.Should().HaveCount(said, "whoever was told once is not told again");
        offer.SettlementReason.Should().Be(ListingOffer.ItemSoldReason);
    }

    /// <summary>
    /// The seller answered with a figure and some words, and the buyer accepted them: the entry that says so repeats
    /// what the seller had written.
    /// </summary>
    [Theory]
    [InlineData(OfferParty.Buyer)]
    [InlineData(OfferParty.Seller)]
    public void An_offer_forgets_what_one_side_wrote_and_keeps_the_rest(OfferParty leaving)
    {
        var buyer = MarketplaceFixtures.NewUserId();
        var seller = MarketplaceFixtures.NewUserId();
        var offer = MarketplaceFixtures.Offer(buyerId: buyer, sellerUserId: seller);
        offer.Counter(seller, OfferTerms.Create(230m, "EUR", 1, "It has a new drum.").Value, Now.AddDays(3), Now, Guid.NewGuid())
            .IsSuccess.Should().BeTrue();
        offer.Accept(buyer, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        offer.HoldsWordsOf(OfferParty.Buyer).Should().BeTrue();
        offer.HoldsWordsOf(OfferParty.Seller).Should().BeTrue();

        offer.ForgetWordsOf(leaving);

        var staying = leaving == OfferParty.Buyer ? OfferParty.Seller : OfferParty.Buyer;
        offer.HoldsWordsOf(leaving).Should().BeFalse("the next run has nothing left to do");
        offer.HoldsWordsOf(staying).Should().BeTrue();
        offer.History.Select(entry => entry.Message).Should().Equal(
            leaving == OfferParty.Buyer
                ? [null, "It has a new drum.", "It has a new drum."]
                : ["Would you take this?", null, null]);
        offer.Terms.Message.Should().Be(leaving == OfferParty.Buyer ? "It has a new drum." : null);
        offer.Terms.Amount.Should().Be(230m, "the figures are both sides'");
        offer.Status.Should().Be(OfferStatus.Accepted);
    }

    [Fact]
    public void A_reason_goes_with_whoever_gave_it_and_the_platforms_own_stays()
    {
        var seller = MarketplaceFixtures.NewUserId();
        var refused = MarketplaceFixtures.Offer(sellerUserId: seller);
        refused.Reject(seller, "My cousin wants it.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        var sold = MarketplaceFixtures.Offer(sellerUserId: seller);
        sold.EndWithSale(Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        refused.ForgetWordsOf(OfferParty.Buyer);
        refused.SettlementReason.Should().Be("My cousin wants it.", "it is not the buyer's");

        refused.ForgetWordsOf(OfferParty.Seller);
        sold.ForgetWordsOf(OfferParty.Seller);

        refused.SettlementReason.Should().BeNull();
        sold.SettlementReason.Should().Be("The item sold.", "nobody wrote that");
    }

    // ── The reservation ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_reservation_that_ends_with_its_seller_says_so_and_an_ordinary_cancellation_does_not()
    {
        var ended = MarketplaceFixtures.Reservation();
        var cancelled = MarketplaceFixtures.Reservation();

        ended.EndWithSeller(MarketplaceListing.ForgottenDescription, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        cancelled.Cancel(MarketplaceFixtures.NewUserId(), "Changed my mind.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        ended.Status.Should().Be(ReservationStatus.Cancelled);
        ended.ClosureReason.Should().Be(MarketplaceListing.ForgottenDescription);

        var said = Raised<ReservationStatusChangedDomainEvent>(ended.DomainEvents);
        said.SellerClosed.Should().BeTrue();
        said.ChangedBy.Should().BeNull("nobody called it off: the seller left");
        Raised<ReservationStatusChangedDomainEvent>(cancelled.DomainEvents).SellerClosed.Should().BeFalse();

        ended.EndWithSeller(MarketplaceListing.ForgottenDescription, Now, Guid.NewGuid()).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_reservation_forgets_the_place_whoever_named_it_and_the_reasons_of_whoever_left()
    {
        var buyer = MarketplaceFixtures.NewUserId();
        var seller = MarketplaceFixtures.NewUserId();
        var reservation = MarketplaceFixtures.Reservation(buyerId: buyer);
        reservation.Cancel(buyer, "My mother is ill.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        reservation.ForgetWordsOf(seller);

        reservation.Window.Place.Should().BeNull("nothing says which side wrote it, and it is often somebody's door");
        reservation.Window.Until.Should().NotBeNull();
        reservation.ClosureReason.Should().Be("My mother is ill.");
        reservation.HoldsWordsOf(seller).Should().BeFalse();
        reservation.HoldsWordsOf(buyer).Should().BeTrue();

        reservation.ForgetWordsOf(buyer);

        reservation.ClosureReason.Should().BeNull();
        reservation.History.Should().OnlyContain(entry => entry.Reason == null);
        reservation.HoldsWordsOf(buyer).Should().BeFalse();
        reservation.ClosedAt.Should().Be(Now, "when it ended is the other side's to know");
    }

    // ── The listing and its seller ───────────────────────────────────────────────────────────

    [Fact]
    public void A_listing_keeps_its_title_and_price_and_nothing_else_the_seller_said()
    {
        var listing = MarketplaceFixtures.PublishableListing(minimumOffer: 200m);
        listing.SetCoordinates(52.52, 13.37).IsSuccess.Should().BeTrue();
        listing.SetTags(["washing-machine"], baseRevision: null).IsSuccess.Should().BeTrue();
        listing.SetAttributes([new ListingAttributeDraft { Key = "colour", Value = "White", DisplayName = "Colour" }], baseRevision: null)
            .IsSuccess.Should().BeTrue();
        listing.AddProviderReference(Guid.NewGuid(), "Seller", "Ask for Ama").IsSuccess.Should().BeTrue();
        listing.AddGuideReference(Guid.NewGuid(), "How to move it").IsSuccess.Should().BeTrue();
        listing.Publish(Now).IsSuccess.Should().BeTrue();
        Refused(listing, "The papers do not match the photographs.");
        listing.MoveTo(ListingStatus.Archived, Now, changedBy: null, MarketplaceListing.ForgottenDescription);
        var said = listing.DomainEvents.Count;
        var opened = listing.Revision;

        listing.HoldsSellersDetails.Should().BeTrue();

        listing.ForgetSeller();

        listing.HoldsSellersDetails.Should().BeFalse("the next run has nothing left to do");
        listing.EnsureRevision(opened).IsFailure.Should().BeTrue("an edit opened before must not put anything back");
        listing.Title.Value.Should().Be("Bosch washing machine", "an offer and a reservation hold no copy of it");
        listing.Price.Amount.Should().Be(250m);
        listing.Price.CurrencyCode.Should().Be("EUR");
        listing.Price.MinimumOffer.Should().BeNull("only the seller could see the floor");
        listing.Location.CountryCode.Should().Be("DE", "a listing cannot be without one");
        listing.Location.CityName.Should().BeNull();
        listing.Latitude.Should().BeNull();
        listing.Longitude.Should().BeNull();
        listing.Slug.Value.Should().Be($"closed-{listing.Id.Value:N}", "it named the town, and has to stay unique");
        listing.Description.Body.Should().Be("The seller closed their account.");
        listing.Description.Summary.Should().NotContain("Six years old");
        listing.MediaReferences.Should().BeEmpty();
        listing.Attributes.Should().BeEmpty();
        listing.Tags.Should().BeEmpty();
        listing.ProviderReferences.Should().BeEmpty();
        listing.GuideReferences.Should().BeEmpty();
        listing.TrustMark.State.Should().Be(ListingVerificationState.None);
        listing.TrustMark.Reason.Should().BeNull("the sentence is about somebody who has left");
        listing.TrustMark.VerificationId.Should().BeNull("a late answer has to find nothing to answer");
        listing.DomainEvents.Should().HaveCount(said, "it is off the market already, and nobody has anything to do about it");
    }

    [Theory]
    [InlineData(SellerKind.Individual, Erased)]
    [InlineData(SellerKind.Business, "Amara's Electricals")]
    public void A_seller_that_is_a_person_loses_the_name_and_a_business_keeps_its_own(SellerKind kind, string shown)
    {
        var seller = MarketplaceFixtures.Seller(kind: kind);
        seller.UpdateProfile(
                SellerIdentity.Create("Amara's Electricals", "Ama Mensah", "HRB 12345", kind, "Ask for Ama.").Value,
                SellerContact.Create("+4930123456", "ama@example.com", "https://example.com", ContactPreference.Any).Value,
                "DE",
                Now,
                baseRevision: null)
            .IsSuccess.Should().BeTrue();
        seller.LinkStorefront(Guid.NewGuid(), baseRevision: null).IsSuccess.Should().BeTrue();
        seller.SetBranding(Guid.NewGuid(), Guid.NewGuid(), baseRevision: null).IsSuccess.Should().BeTrue();
        seller.ApplyReviewSummary(SellerReviewSummary.FromRatings([5, 4]));
        seller.RecordSale();
        seller.HoldsOwnersDetails.Should().BeTrue();
        var opened = seller.Revision;

        seller.ForgetOwner(Erased);

        seller.HoldsOwnersDetails.Should().BeFalse("the next run has nothing left to do");
        seller.Revision.Should().BeGreaterThan(opened, "an edit opened before must not put anything back");
        seller.Identity.DisplayName.Should().Be(shown, "asked of the kind: a person with a page in the directory is a person");
        seller.Identity.Kind.Should().Be(kind);
        seller.Identity.LegalName.Should().BeNull();
        seller.Identity.RegistrationNumber.Should().BeNull();
        seller.Identity.Bio.Should().BeNull();
        seller.Contact.Should().Be(SellerContact.InAppOnly);
        seller.ProviderId.Should().BeNull();
        seller.LogoMediaId.Should().BeNull();
        seller.BannerMediaId.Should().BeNull();
        seller.TrustMark.State.Should().Be(ListingVerificationState.None);
        seller.Slug.Value.Should().Be($"deleted-{seller.Id.Value:N}");
        seller.ReviewSummary.TotalReviews.Should().Be(2, "the reviews are their authors', and stay");
        seller.Statistics.SoldListings.Should().Be(1);
    }

    // ── Reviews and reports ──────────────────────────────────────────────────────────────────

    [Fact]
    public void A_review_loses_the_reply_and_keeps_what_the_buyer_wrote()
    {
        var review = SellerReview.Write(
            MarketplaceFixtures.NewSellerId(),
            MarketplaceFixtures.NewUserId(),
            MarketplaceFixtures.NewUserId(),
            ListingReservationId.New(),
            MarketplaceFixtures.NewListingId(),
            2,
            "Broken",
            "It leaked.",
            Now).Value;
        review.Respond("It did not leak when you saw it.", Now).IsSuccess.Should().BeTrue();

        review.ForgetResponse();

        review.Response.Should().BeNull();
        review.RespondedAt.Should().BeNull();
        review.Body.Should().Be("It leaked.");
        review.CountsTowardsSummary.Should().BeTrue();
    }

    /// <summary>
    /// Upholding a report credits whoever filed it. One whose reporter was erased has nobody to credit, and its
    /// identifier must not come out as if it were a member's.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_decision_on_a_report_is_announced_only_while_somebody_filed_it(bool erased)
    {
        var report = ListingReport.File(
            ListingReportId.New(),
            MarketplaceFixtures.NewListingId(),
            MarketplaceFixtures.NewSellerId(),
            MarketplaceFixtures.NewUserId(),
            ListingReportReason.Fraud,
            "Asked me for a deposit.",
            totalReports: 1,
            Now).Value;

        if (erased)
        {
            report.ForgetReporter();
        }

        report.IsReporterForgotten.Should().Be(erased);
        report.Resolve(ListingReportStatus.Actioned, UserId.New(), "Upheld.", Now).IsSuccess.Should().BeTrue();

        report.Status.Should().Be(ListingReportStatus.Actioned);
        report.Detail.Should().Be("Asked me for a deposit.", "what was said stays, whoever said it");
        report.DomainEvents.OfType<ListingReportResolvedDomainEvent>().Should().HaveCount(erased ? 0 : 1);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    /// <summary>A check that was asked for and refused, with the sentence a reviewer writes about it.</summary>
    private static void Refused(MarketplaceListing listing, string reason)
    {
        var verification = Guid.NewGuid();

        listing.SubmitForVerification(Now, MarketplaceFixtures.NewUserId(), verification).IsSuccess.Should().BeTrue();
        listing.ApplyVerificationDecision(
                ListingVerificationState.Rejected, verification, badge: null, reason, Now.AddMinutes(1))
            .IsSuccess.Should().BeTrue();

        listing.TrustMark.Reason.Should().Be(reason);
    }

    /// <summary>The last of its kind.</summary>
    private static T Raised<T>(IEnumerable<object> events) => events.OfType<T>().Last();
}
