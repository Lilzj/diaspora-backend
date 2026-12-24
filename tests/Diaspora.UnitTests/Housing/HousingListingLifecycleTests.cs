using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Policies;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>
/// The listing lifecycle, and the two places it differs from every other listing in the platform:
/// Published and Available are separate states, and Occupied is not terminal.
/// </summary>
public class HousingListingLifecycleTests
{
    private static readonly DateTimeOffset Now = HousingFixtures.Now;

    [Fact]
    public void A_new_listing_is_a_private_draft()
    {
        var listing = HousingFixtures.Listing();

        listing.Status.Should().Be(HousingListingStatus.Draft);
        listing.Visibility.Should().Be(HousingVisibility.Private);
        listing.PublishedAt.Should().BeNull();
    }

    /// <summary>
    /// The module's one readiness rule. A property with no photograph is a property members assume
    /// does not exist, so publication refuses it rather than shipping a card with a grey box.
    /// </summary>
    [Fact]
    public void A_listing_with_no_photograph_cannot_be_published()
    {
        var listing = HousingFixtures.Listing();

        listing.IsPublishable.Should().BeFalse();
        listing.Publish(Now).IsFailure.Should().BeTrue();
    }

    /// <summary>
    /// The distinction that justifies two states: a flat advertised in March for a June tenancy is
    /// discoverable and not yet occupiable, and one status cannot say both.
    /// </summary>
    [Fact]
    public void Publishing_a_property_whose_move_in_date_has_not_arrived_lands_in_published()
    {
        var listing = HousingFixtures.Listing(availableFrom: Now.AddMonths(3));

        listing.AttachMedia(Guid.NewGuid(), HousingMediaRole.Cover, null, Now);

        listing.Publish(Now).IsSuccess.Should().BeTrue();

        listing.Status.Should().Be(HousingListingStatus.Published);
        listing.Visibility.Should().Be(HousingVisibility.Public);
    }

    [Fact]
    public void Publishing_a_property_that_is_ready_now_lands_in_available()
    {
        var listing = HousingFixtures.PublishedListing();

        listing.Status.Should().Be(HousingListingStatus.Available);
        listing.FirstPublishedAt.Should().Be(Now);
    }

    /// <summary>
    /// A property coming back after a tenancy is not a new one. Consumers notify differently on the
    /// two, and a member should not be told about a home they have already rejected.
    /// </summary>
    [Fact]
    public void Republishing_after_a_tenancy_is_not_a_first_publication()
    {
        var listing = HousingFixtures.PublishedListing();

        listing.MoveTo(HousingListingStatus.Unavailable, Now);
        listing.ClearDomainEvents();

        listing.MoveTo(HousingListingStatus.Available, Now.AddMonths(6));

        listing.FirstPublishedAt.Should().Be(
            Now, "the first publication never moves, which is what time-to-let is measured from");
    }

    /// <summary>
    /// The difference from B10: a sold bicycle is gone, and a let flat always comes back.
    /// </summary>
    [Fact]
    public void An_occupied_property_can_return_to_the_market()
    {
        HousingListingStatusTransitions
            .CanTransition(HousingListingStatus.Occupied, HousingListingStatus.Available)
            .Should().BeTrue("tenancies end, and re-letting is the normal case rather than the odd one");

        HousingListingStatusTransitions
            .IsTerminal(HousingListingStatus.Occupied)
            .Should().BeFalse();
    }

    /// <summary>
    /// Publishing one that is let says that its tenants are leaving. That is said first, so that whoever hears of the
    /// publication reads a home with its units free. Of two publications at once only one goes through, which is what
    /// the revision is for.
    /// </summary>
    [Fact]
    public void Publishing_a_home_that_is_let_gives_its_units_back()
    {
        var home = HousingFixtures.PublishedListing(totalUnits: 2);
        Settle(home, held: 2);
        Settle(home, occupied: 2);
        home.Status.Should().Be(HousingListingStatus.Occupied);
        home.ClearDomainEvents();
        var revision = home.Revision;

        home.Publish(Now).IsSuccess.Should().BeTrue();

        home.Status.Should().Be(HousingListingStatus.Available);
        home.Revision.Should().BeGreaterThan(revision);
        home.DomainEvents[0].Should().BeOfType<HousingUnitsVacatedDomainEvent>().Which.Units.Should().Be(2);
        var published = home.DomainEvents.OfType<HousingListingPublishedDomainEvent>().Should().ContainSingle().Subject;
        published.IsFirstPublication.Should().BeFalse();
        published.WasLet.Should().BeTrue();
    }

    /// <summary>Only one with every unit let was taken off the number of homes there are.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Publishing_a_home_with_a_unit_free_does_not_say_that_it_was_let(int occupied)
    {
        var home = HousingFixtures.PublishedListing(totalUnits: 2);

        if (occupied > 0)
        {
            Settle(home, held: occupied);
            Settle(home, occupied: occupied);
        }

        home.MakeUnavailable(Now, null, null).IsSuccess.Should().BeTrue();
        home.ClearDomainEvents();

        home.Publish(Now).IsSuccess.Should().BeTrue();

        home.DomainEvents.OfType<HousingListingPublishedDomainEvent>().Should().ContainSingle()
            .Which.WasLet.Should().BeFalse();
    }

    [Fact]
    public void A_home_with_a_unit_free_is_still_on_offer()
    {
        var home = HousingFixtures.PublishedListing(totalUnits: 2);
        Settle(home, held: 1);
        Settle(home, occupied: 1);

        home.Publish(Now).Error.Should().Be(HousingErrors.ListingAlreadyPublished);
    }

    /// <summary>The request stays open while the home is off, so its unit is still spoken for afterwards.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_home_that_comes_back_with_a_request_open_is_reserved(bool wasArchived)
    {
        var home = HousingFixtures.PublishedListing();
        Settle(home, held: 1);

        if (wasArchived)
        {
            home.Archive(Now, null, null).IsSuccess.Should().BeTrue();
            home.RestoreFromArchive(Now, null).IsSuccess.Should().BeTrue();
        }
        else
        {
            home.MakeUnavailable(Now, null, null).IsSuccess.Should().BeTrue();
        }

        home.Publish(Now).IsSuccess.Should().BeTrue();

        home.Status.Should().Be(HousingListingStatus.Reserved);
    }

    [Fact]
    public void A_home_that_staff_have_hidden_is_not_told_to_add_a_photograph()
    {
        var home = HousingFixtures.PublishedListing();
        home.MakeUnavailable(Now, null, null).IsSuccess.Should().BeTrue();
        home.Hide("Under review.", null, Now);

        home.Publish(Now).Error.Should().Be(HousingErrors.ListingHeldByStaff);
    }

    [Fact]
    public void A_last_day_that_has_passed_does_not_come_along()
    {
        var home = HousingFixtures.PublishedListing();
        home.SetAvailabilityWindow(null, Now.AddDays(30), null, null, baseRevision: null).IsSuccess.Should().BeTrue();

        home.Publish(Now.AddDays(31)).IsSuccess.Should().BeTrue();

        home.Availability.AvailableUntil.Should().BeNull();
        home.Status.Should().Be(HousingListingStatus.Available);
    }

    /// <summary>
    /// <b>A home can be asked for exactly while it has a unit free.</b> Its state follows its units, and where the
    /// table lacks a move it stays behind: a home offered for a later day could not be reserved at all. So this goes
    /// through every way in which people can ask, call it off, move in and move out, five steps deep.
    /// </summary>
    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 30)]
    [InlineData(2, 0)]
    [InlineData(2, 30)]
    public void A_home_can_be_asked_for_while_it_has_a_unit_free(int units, int freeInDays)
    {
        for (var way = 0; way < 1024; way++)
        {
            var home = HousingFixtures.Listing(units, availableFrom: Now.AddDays(freeInDays));
            home.AttachMedia(Guid.NewGuid(), HousingMediaRole.Cover, null, Now);
            home.Publish(Now).IsSuccess.Should().BeTrue();

            for (int step = 0, rest = way; step < 5; step++, rest /= 4)
            {
                var hasOneFree = home.Availability.HasUnitsRemaining;
                HousingListingStatusTransitions.AcceptsReservations(home.Status).Should().Be(hasOneFree);

                var settled = (rest % 4) switch
                {
                    0 => home.SettleUnits(held: 1, released: 0, occupied: 0, vacated: 0, Now),
                    1 => home.SettleUnits(held: 0, released: 1, occupied: 0, vacated: 0, Now),
                    2 => home.SettleUnits(held: 0, released: 0, occupied: 1, vacated: 0, Now),
                    _ => home.SettleUnits(held: 0, released: 0, occupied: 0, vacated: 1, Now)
                };

                settled.IsSuccess.Should().Be(rest % 4 != 0 || hasOneFree);
            }
        }
    }

    /// <summary>
    /// Unavailable is the state a landlord redecorating for a fortnight needs, and it must not cost
    /// them their listing age or their view count.
    /// </summary>
    [Fact]
    public void Unavailable_returns_to_available_without_republication()
    {
        var listing = HousingFixtures.PublishedListing();

        listing.MakeUnavailable(Now, null, "Redecorating.").IsSuccess.Should().BeTrue();
        listing.Status.Should().Be(HousingListingStatus.Unavailable);

        listing.MoveTo(HousingListingStatus.Available, Now.AddDays(14))
            .IsSuccess.Should().BeTrue();

        listing.PublishedAt.Should().Be(Now, "it never stopped being published");
    }

    /// <summary>
    /// Archived returns only to Draft: a property that has been off the market wants its rent, its
    /// dates and its photographs looked at before anybody is shown it again.
    /// </summary>
    [Fact]
    public void An_archived_property_comes_back_as_a_draft_and_nothing_else()
    {
        HousingListingStatusTransitions.From(HousingListingStatus.Archived)
            .Should().BeEquivalentTo([HousingListingStatus.Draft]);
    }

    [Fact]
    public void Restoring_from_archive_makes_it_private_again()
    {
        var listing = HousingFixtures.PublishedListing();

        listing.Archive(Now, null, null);
        listing.RestoreFromArchive(Now.AddDays(1), null).IsSuccess.Should().BeTrue();

        listing.Status.Should().Be(HousingListingStatus.Draft);
        listing.Visibility.Should().Be(HousingVisibility.Private);
    }

    [Fact]
    public void An_archived_property_cannot_be_edited_until_it_is_restored()
    {
        var listing = HousingFixtures.PublishedListing();

        listing.Archive(Now, null, null);

        listing.SetTotalUnits(3, baseRevision: null)
            .IsFailure.Should().BeTrue();
    }

    /// <summary>
    /// Viewings stay open on a reserved property, and reservations do not. Reservations fall
    /// through, and the second person in the queue is who the landlord calls when they do.
    /// </summary>
    [Fact]
    public void A_reserved_property_still_takes_viewings_but_not_reservations()
    {
        HousingListingStatusTransitions
            .AcceptsViewings(HousingListingStatus.Reserved).Should().BeTrue();

        HousingListingStatusTransitions
            .AcceptsReservations(HousingListingStatus.Reserved).Should().BeFalse();
    }

    /// <summary>
    /// Optimistic concurrency. A landlord and a moderator do edit the same listing, and an agency's
    /// staff genuinely do edit it from two desks.
    /// </summary>
    [Fact]
    public void A_save_against_a_stale_revision_is_refused()
    {
        var listing = HousingFixtures.Listing();
        var revision = listing.Revision;

        listing.SetTotalUnits(2, baseRevision: revision).IsSuccess.Should().BeTrue();

        listing.SetTotalUnits(3, baseRevision: revision)
            .IsFailure.Should().BeTrue("somebody else moved it on");
    }

    /// <summary>
    /// A member opening a listing while its landlord is editing it must not make the landlord's
    /// save fail.
    /// </summary>
    [Fact]
    public void Recording_a_view_does_not_bump_the_revision()
    {
        var listing = HousingFixtures.PublishedListing();
        var revision = listing.Revision;

        listing.RecordView(isUnique: true);

        listing.Revision.Should().Be(revision);
        listing.Engagement.ViewCount.Should().Be(1);
    }

    private static void Settle(HousingListing home, int held = 0, int occupied = 0) =>
        home.SettleUnits(held, released: 0, occupied, vacated: 0, Now).IsSuccess.Should().BeTrue();
}
