using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>The name on a seller's page, and the badge beside it — 24 Dec 2026.</summary>
public sealed class SellerNameTests
{
    private const string Name = "Amara's Electricals";

    private static readonly DateTimeOffset Approved = MarketplaceFixtures.Now.AddDays(2);
    private static readonly DateTimeOffset Changed = MarketplaceFixtures.Now.AddDays(9);

    [Fact]
    public void A_new_name_takes_the_badge_off_and_says_so()
    {
        var seller = Verified();
        var check = seller.TrustMark.VerificationId;

        Update(seller, Named("Quayside Lamps")).IsSuccess.Should().BeTrue();

        seller.TrustMark.Should().Be(ListingTrustMark.Cleared(check, reason: null, Approved));
        ShouldHaveTold(seller);
    }

    [Fact]
    public void A_name_that_somebody_has_read_keeps_it()
    {
        var seller = Verified();

        Update(seller, Named("Quayside Lamps"), isNameRead: true).IsSuccess.Should().BeTrue();

        seller.IsVerified.Should().BeTrue();
    }

    /// <summary>A buyer never sees the registered name, and what a seller writes about themselves is no name.</summary>
    [Fact]
    public void Nothing_else_on_the_page_takes_it_off()
    {
        var seller = Verified();

        Update(seller, SellerIdentity.Create(Name, "Quayside Ltd", "HRB 1", SellerKind.Individual, "Since 2011.").Value)
            .IsSuccess.Should().BeTrue();

        seller.IsVerified.Should().BeTrue();
    }

    /// <summary>The badge went without a word until 24 Dec 2026, so it stayed beside their items in a search.</summary>
    [Fact]
    public void A_seller_who_changes_type_says_that_the_badge_is_gone()
    {
        var seller = Verified();

        Update(seller, SellerIdentity.Create(Name, null, null, SellerKind.Business).Value).IsSuccess.Should().BeTrue();

        ShouldHaveTold(seller);
    }

    /// <summary>An edit that was opened before the badge came or went would be saved beside what nobody has seen it with.</summary>
    [Fact]
    public void The_revision_moves_with_the_badge()
    {
        var seller = MarketplaceFixtures.Seller();
        var opened = seller.Revision;

        seller.ApplyStandingVerification(Guid.NewGuid(), "Identity", Approved, Approved);

        Update(seller, Named("Quayside Lamps"), baseRevision: opened).Error.Should().Be(MarketplaceErrors.RevisionConflict);
        var withBadge = seller.Revision;

        seller.ApplyNameCheck(ListingVerificationState.Revoked, Guid.NewGuid(), null, Changed, Changed);

        seller.Revision.Should().BeGreaterThan(withBadge);
    }

    /// <summary>Whoever is behind the page has to have been checked too.</summary>
    [Fact]
    public void A_name_alone_never_gives_a_badge() =>
        MarketplaceFixtures.Seller()
            .Invoking(seller => seller.ApplyNameCheck(
                ListingVerificationState.Verified, Guid.NewGuid(), null, Approved, Approved))
            .Should().Throw<ArgumentOutOfRangeException>();

    private static SellerIdentity Named(string name) =>
        SellerIdentity.Create(name, null, null, SellerKind.Individual).Value;

    private static SellerProfile Verified()
    {
        var seller = MarketplaceFixtures.Seller(displayName: Name);
        seller.ApplyStandingVerification(Guid.NewGuid(), "Identity", Approved, Approved);
        seller.ClearDomainEvents();

        return seller;
    }

    private static Result Update(
        SellerProfile seller, SellerIdentity identity, bool isNameRead = false, int? baseRevision = null) =>
        seller.UpdateProfile(identity, seller.Contact, "DE", Changed, baseRevision, isNameRead: isNameRead);

    private static void ShouldHaveTold(SellerProfile seller)
    {
        var told = seller.DomainEvents.OfType<SellerVerificationChangedDomainEvent>().Should().ContainSingle().Subject;
        told.PreviousState.Should().Be(ListingVerificationState.Verified);
        told.CurrentState.Should().Be(ListingVerificationState.None);
        told.ChangedAt.Should().Be(Changed, "that is when a buyer stops seeing it");
    }
}
