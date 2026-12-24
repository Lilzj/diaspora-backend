using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Reports;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Modules.Housing.Domain.Reviews;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>
/// What an erasure asks of the Housing aggregates (22 Dec 2026, PR 5b): what each forgets and what it keeps, that a
/// second time finds nothing left to forget, and what its endings say to whoever has to be told.
/// </summary>
public sealed class HousingErasureDomainTests
{
    private const string LandlordClosed = "The landlord closed their account.";
    private const string Erased = "Deleted member";

    private static readonly DateTimeOffset Now = HousingFixtures.Now;

    // ── The viewing ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_viewing_that_ends_with_its_landlord_says_so_and_an_ordinary_cancellation_does_not(bool agreed)
    {
        var ended = HousingFixtures.Viewing();
        var cancelled = HousingFixtures.Viewing();

        if (agreed)
        {
            ended.Schedule(HousingFixtures.NewUserId(), Now.AddDays(3), null, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
            cancelled.Schedule(HousingFixtures.NewUserId(), Now.AddDays(3), null, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        }

        ended.EndWithLandlord(LandlordClosed, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        cancelled.Cancel(HousingFixtures.NewUserId(), "The boiler broke.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        ended.Status.Should().Be(HousingViewingStatus.Cancelled);
        ended.ClosureReason.Should().Be(LandlordClosed);
        ended.IsOpen.Should().BeFalse();

        var said = Raised<HousingViewingStatusChangedDomainEvent>(ended.DomainEvents);
        said.LandlordClosed.Should().BeTrue();
        said.ChangedBy.Should().BeNull("nobody called it off: the landlord left");
        Raised<HousingViewingStatusChangedDomainEvent>(cancelled.DomainEvents).LandlordClosed.Should().BeFalse();
    }

    [Fact]
    public void A_viewing_that_is_over_cannot_end_a_second_time()
    {
        var viewing = HousingFixtures.Viewing();
        viewing.Cancel(HousingFixtures.NewUserId(), null, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        var said = viewing.DomainEvents.Count;

        viewing.EndWithLandlord(LandlordClosed, Now, Guid.NewGuid()).IsFailure.Should().BeTrue();

        viewing.DomainEvents.Should().HaveCount(said, "whoever was told once is not told again");
        viewing.ClosureReason.Should().BeNull();
    }

    /// <summary>Where to meet is only ever the landlord's to say. What the seeker asked stays the seeker's.</summary>
    [Fact]
    public void A_viewing_forgets_where_to_meet_and_why_the_landlord_called_it_off()
    {
        var landlord = HousingFixtures.NewUserId();
        var seeker = HousingFixtures.NewUserId();
        var viewing = HousingFixtures.Viewing(seekerId: seeker);
        viewing.Schedule(landlord, Now.AddDays(3), "The blue gate", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        viewing.Cancel(landlord, "My sister is moving in.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        viewing.HoldsWordsOfLandlord(landlord).Should().BeTrue();

        viewing.ForgetLandlord(landlord);

        viewing.HoldsWordsOfLandlord(landlord).Should().BeFalse("the next run has nothing left to do");
        viewing.Window.Place.Should().BeNull();
        viewing.Window.ConfirmedAt.Should().Be(Now.AddDays(3), "when it was is on the seeker's own record");
        viewing.ClosureReason.Should().BeNull();
        viewing.History.Should().OnlyContain(entry => entry.Reason == null);
        viewing.Message.Should().Be("Could I come round on Saturday?");
        viewing.Status.Should().Be(HousingViewingStatus.Cancelled);
    }

    [Fact]
    public void A_seekers_own_reason_for_calling_a_viewing_off_is_not_the_landlords_to_take()
    {
        var landlord = HousingFixtures.NewUserId();
        var seeker = HousingFixtures.NewUserId();
        var viewing = HousingFixtures.Viewing(seekerId: seeker);
        viewing.Cancel(seeker, "I found a place nearer.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        viewing.HoldsWordsOfLandlord(landlord).Should().BeFalse();
        viewing.ForgetLandlord(landlord);

        viewing.ClosureReason.Should().Be("I found a place nearer.");
    }

    // ── The request for a home ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_request_that_ends_with_its_landlord_says_so_and_an_ordinary_cancellation_does_not(bool accepted)
    {
        var ended = HousingFixtures.Reservation();
        var cancelled = HousingFixtures.Reservation();

        if (accepted)
        {
            ended.Accept(HousingFixtures.NewUserId(), null, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
            cancelled.Accept(HousingFixtures.NewUserId(), null, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        }

        ended.EndWithLandlord(LandlordClosed, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        cancelled.Cancel(HousingFixtures.NewUserId(), "The last tenant is staying.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        ended.Status.Should().Be(HousingReservationStatus.Cancelled, "nobody decided against this seeker");
        ended.ClosureReason.Should().Be(LandlordClosed);
        ended.HoldsUnits.Should().BeFalse();

        var said = Raised<HousingReservationStatusChangedDomainEvent>(ended.DomainEvents);
        said.LandlordClosed.Should().BeTrue();
        said.ChangedBy.Should().BeNull("nobody called it off: the landlord left");
        Raised<HousingReservationStatusChangedDomainEvent>(cancelled.DomainEvents).LandlordClosed.Should().BeFalse();

        ended.EndWithLandlord(LandlordClosed, Now, Guid.NewGuid()).IsFailure.Should().BeTrue("it is over");
    }

    /// <summary>What two people have signed does not end because one of them left the platform.</summary>
    [Fact]
    public void A_signed_agreement_does_not_end_with_its_landlord()
    {
        var landlord = HousingFixtures.NewUserId();
        var signed = HousingFixtures.Reservation();
        signed.RecordLeaseSigned(landlord, Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();
        var said = signed.DomainEvents.Count;

        signed.EndWithLandlord(LandlordClosed, Now, Guid.NewGuid()).IsFailure.Should().BeTrue();

        signed.Status.Should().Be(HousingReservationStatus.LeaseSigned);
        signed.HoldsUnits.Should().BeTrue();
        signed.DomainEvents.Should().HaveCount(said);
    }

    [Fact]
    public void A_request_forgets_what_one_side_wrote_and_keeps_the_terms()
    {
        var landlord = HousingFixtures.NewUserId();
        var seeker = HousingFixtures.NewUserId();
        var request = RequestOf(seeker, "I start work in Ebene next month.");
        request.Decline(landlord, "My cousin wants it.", Now, Guid.NewGuid()).IsSuccess.Should().BeTrue();

        request.ForgetWordsOf(seeker);

        request.Message.Should().BeNull();
        request.ClosureReason.Should().Be("My cousin wants it.", "it is not the seeker's");
        request.HoldsWordsOf(seeker).Should().BeFalse();
        request.HoldsWordsOf(landlord).Should().BeTrue();

        request.ForgetWordsOf(landlord);

        request.ClosureReason.Should().BeNull();
        request.History.Should().OnlyContain(entry => entry.Reason == null);
        request.HoldsWordsOf(landlord).Should().BeFalse();
        request.Terms.AgreedRent.Should().Be(1_200m, "the figures are both sides'");
        request.Status.Should().Be(HousingReservationStatus.Declined);
    }

    // ── The home and its landlord ────────────────────────────────────────────────────────────

    [Fact]
    public void A_home_keeps_its_title_and_rent_and_nothing_that_says_where_it_is()
    {
        var home = HousingFixtures.Listing(totalUnits: 3, shared: true);
        home.ChangeLocation(
                HousingFixtures.Location(),
                PropertyAddress.Create("14 Rye Lane", "Flat 3", "SE15 4RX", 51.4721, -0.0692).Value,
                baseRevision: null)
            .IsSuccess.Should().BeTrue();
        home.SetAmenities([HousingAmenityAssignment.Create("wifi", "The code is on the fridge")], baseRevision: null)
            .IsSuccess.Should().BeTrue();
        home.SetHouseRules([HouseRule.Create(Guid.NewGuid(), "No shoes indoors, please.", 1)], baseRevision: null)
            .IsSuccess.Should().BeTrue();
        home.SetRoommatePreferences(RoommatePreferences.Create(minimumAge: 25, languages: ["mfe"]).Value, baseRevision: null)
            .IsSuccess.Should().BeTrue();
        home.SetProviderReferences([HousingProviderReference.Create(Guid.NewGuid(), "Rose Hill Movers")])
            .IsSuccess.Should().BeTrue();
        home.SetGuideReferences([HousingGuideReference.Create(Guid.NewGuid(), "Renting in Peckham", "renting", 1)])
            .IsSuccess.Should().BeTrue();
        home.AttachMedia(Guid.NewGuid(), HousingMediaRole.Cover, "Our front room", Now).IsSuccess.Should().BeTrue();
        home.Publish(Now).IsSuccess.Should().BeTrue();
        Refused(home, "The deeds name somebody else.");
        home.Archive(Now, changedBy: null, HousingListing.ForgottenDescription).IsSuccess.Should().BeTrue();
        var said = home.DomainEvents.Count;
        var opened = home.Revision;

        home.HoldsLandlordsDetails.Should().BeTrue();

        home.ForgetLandlord();

        home.HoldsLandlordsDetails.Should().BeFalse("the next run has nothing left to do");
        home.EnsureRevision(opened).IsFailure.Should().BeTrue("an edit opened before must not put anything back");
        home.Address.Should().Be(PropertyAddress.Undisclosed, "it is a door somebody could go and knock on");
        home.Address.Line1.Should().BeNull();
        home.Address.PostalCode.Should().BeNull();
        home.Address.Latitude.Should().BeNull();
        home.Address.Longitude.Should().BeNull();
        home.Location.CountryCode.Should().Be("GB", "a home cannot be without one");
        home.Location.CityName.Should().BeNull();
        home.Location.NeighborhoodName.Should().BeNull();
        home.Location.NeighborhoodAreaId.Should().BeNull();
        home.Slug.Value.Should().Be($"closed-{home.Id.Value:N}", "it named the place, and has to stay unique");
        home.Title.Value.Should().Be("Bright two-bed flat near the station", "a viewing and a request hold no copy of it");
        home.Price.Amount.Should().Be(1_200m);
        home.Description.Summary.Should().Be("The landlord closed their account.");
        home.Description.Body.Should().Be("The landlord closed their account.", "the page shows this one and not the summary");
        home.Amenities.Should().BeEmpty();
        home.HouseRules.Should().BeEmpty();
        home.MediaReferences.Should().BeEmpty();
        home.ProviderReferences.Should().BeEmpty();
        home.GuideReferences.Should().BeEmpty();
        home.RoommatePreferences.Should().Be(RoommatePreferences.None);
        home.TrustMark.Should().Be(HousingTrustMark.Unverified, "the sentence goes, and so does the case a late answer looks for");
        home.DomainEvents.Should().HaveCount(said, "it is off the market already, and nobody has anything to do about it");
    }

    /// <summary>
    /// A request can end after its home was deleted, and what it held has to come back all the same. Nobody may take
    /// a unit of one that is gone.
    /// </summary>
    [Fact]
    public void A_deleted_home_takes_its_units_back_and_gives_none_out()
    {
        var home = HousingFixtures.PublishedListing(totalUnits: 3);
        home.SettleUnits(held: 2, released: 0, occupied: 0, vacated: 0, Now).IsSuccess.Should().BeTrue();
        home.MarkDeleted(Now, null);
        var status = home.Status;

        home.SettleUnits(held: 0, released: 1, occupied: 0, vacated: 0, Now).IsSuccess.Should().BeTrue();

        home.Availability.ReservedUnits.Should().Be(1);
        home.Status.Should().Be(status, "it is not back on the market");
        home.SettleUnits(held: 1, released: 0, occupied: 0, vacated: 0, Now).IsFailure.Should().BeTrue();
    }

    [Theory]
    [InlineData(LandlordKind.Individual, Erased)]
    [InlineData(LandlordKind.EstateAgent, "Rose Hill Lettings")]
    public void A_landlord_that_is_a_person_loses_the_name_and_a_business_keeps_its_own(LandlordKind kind, string shown)
    {
        var landlord = HousingFixtures.Landlord(kind);
        landlord.Update(
                baseRevision: null,
                HousingFixtures.Now,
                LandlordIdentity.Create("Rose Hill Lettings", kind, "Ama Mensah", "GB-123456").Value,
                LandlordContact.Create("+447700900123", "ama@example.com", "https://example.com", showPublicly: true).Value,
                bio: "I live next door.")
            .IsSuccess.Should().BeTrue();
        landlord.SetLogo(Guid.NewGuid());
        landlord.LinkProvider(Guid.NewGuid(), baseRevision: null).IsSuccess.Should().BeTrue();
        landlord.ApplyReviewSummary(LandlordReviewSummary.FromRatings([5, 4]));
        landlord.RecordLet();
        landlord.HoldsOwnersDetails.Should().BeTrue();
        var opened = landlord.Revision;

        landlord.ForgetOwner(Erased);

        landlord.HoldsOwnersDetails.Should().BeFalse("the next run has nothing left to do");
        landlord.Revision.Should().BeGreaterThan(opened, "an edit opened before must not put anything back");
        landlord.Identity.DisplayName.Should().Be(shown);
        landlord.Identity.Kind.Should().Be(kind);
        landlord.Identity.LegalName.Should().BeNull();
        landlord.Identity.RegistrationNumber.Should().BeNull();
        landlord.Contact.Should().Be(LandlordContact.None);
        landlord.Bio.Should().BeNull();
        landlord.LogoMediaId.Should().BeNull();
        landlord.ProviderId.Should().BeNull();
        landlord.TrustMark.Should().Be(HousingTrustMark.Unverified);
        landlord.Slug.Value.Should().Be($"deleted-{landlord.Id.Value:N}");
        landlord.ReviewSummary.TotalReviews.Should().Be(2, "the reviews are their authors', and stay");
    }

    // ── Reviews, neighbourhoods and reports ──────────────────────────────────────────────────

    [Fact]
    public void A_review_loses_the_reply_and_keeps_what_the_tenant_wrote()
    {
        var review = LandlordReview.Write(
            HousingFixtures.NewLandlordId(),
            HousingFixtures.NewUserId(),
            HousingFixtures.NewUserId(),
            HousingReservationId.New(),
            HousingFixtures.NewListingId(),
            2,
            "Damp",
            "The wall behind the bed was wet.",
            Now).Value;
        review.Respond("It was dry when you moved in.", Now).IsSuccess.Should().BeTrue();

        review.ForgetResponse();

        review.Response.Should().BeNull();
        review.RespondedAt.Should().BeNull();
        review.Body.Should().Be("The wall behind the bed was wet.");
        review.Rating.Should().Be(2);
    }

    /// <summary>Agreeing with somebody is announced with a name on it. Counting again without somebody is not.</summary>
    [Fact]
    public void An_insight_counts_who_is_left_without_saying_who_went()
    {
        var insight = HousingFixtures.Insight(HousingFixtures.NeighborhoodProfile());
        insight.Approve(HousingFixtures.NewUserId(), null, Now).IsSuccess.Should().BeTrue();
        insight.Endorse(HousingFixtures.NewUserId(), 2, Now).IsSuccess.Should().BeTrue();
        var said = insight.DomainEvents.Count;

        insight.RecountEndorsements(1);

        insight.EndorsementCount.Should().Be(1);
        insight.DomainEvents.Should().HaveCount(said);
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
        var report = HousingReport.File(
            HousingReportId.New(),
            HousingFixtures.NewListingId(),
            HousingFixtures.NewLandlordId(),
            HousingFixtures.NewUserId(),
            HousingReportReason.Scam,
            "Asked me for a deposit before I had seen it.",
            totalReports: 1,
            Now).Value;

        if (erased)
        {
            report.ForgetReporter();
        }

        report.IsReporterForgotten.Should().Be(erased);
        report.Resolve(HousingFixtures.NewUserId(), upheld: true, "Upheld.", Now).IsSuccess.Should().BeTrue();

        report.Status.Should().Be(HousingReportStatus.Upheld);
        report.Detail.Should().Be("Asked me for a deposit before I had seen it.", "what was said stays, whoever said it");
        report.DomainEvents.OfType<HousingReportUpheldDomainEvent>().Should().HaveCount(erased ? 0 : 1);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private static HousingReservation RequestOf(UserId seeker, string message) =>
        HousingReservation.Open(
            HousingReservationId.New(),
            HousingFixtures.NewListingId(),
            HousingFixtures.NewLandlordId(),
            seeker,
            1,
            HousingFixtures.Terms(),
            Now,
            Guid.NewGuid(),
            message: message).Value;

    /// <summary>A check that was asked for and refused, with the sentence a reviewer writes about it.</summary>
    private static void Refused(HousingListing home, string reason)
    {
        var verification = Guid.NewGuid();

        home.SubmitForVerification(verification, HousingFixtures.NewUserId(), Now).IsSuccess.Should().BeTrue();
        home.ApplyVerificationOutcome(
            HousingVerificationState.Rejected, verification, badge: null, reason, Now.AddMinutes(1));

        home.TrustMark.Reason.Should().Be(reason);
    }

    /// <summary>The last of its kind: a viewing that was agreed first has said so as well.</summary>
    private static T Raised<T>(IEnumerable<object> events) => events.OfType<T>().Last();
}
