using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Events;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>
/// Which of Trust's decisions a seller and a listing take — 22 Dec 2026. Both keep the same mark by the same rules,
/// so every rule is asked of both.
/// </summary>
public sealed class MarketplaceVerificationDecisionTests
{
    private const string Seller = "seller";
    private const string Listing = "listing";

    private static readonly DateTimeOffset Asked = MarketplaceFixtures.Now;
    private static readonly DateTimeOffset Decided = Asked.AddDays(2);

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void Only_a_different_case_replaces_the_one_being_waited_for(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Ask(verification).Error.Should().Be(MarketplaceErrors.VerificationAlreadyPending);

        var another = Guid.NewGuid();
        subject.Ask(another).IsSuccess.Should().BeTrue();
        subject.Mark().Should().Be(ListingTrustMark.Pending(Asked, another));
    }

    /// <summary>Until Trust answers, the mark holds the time of asking, by a clock that need not agree with Trust's.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void The_moment_of_asking_never_makes_a_decision_too_old(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(ListingVerificationState.Verified, verification, Asked.AddSeconds(-1));

        subject.Mark().IsVerified.Should().BeTrue();
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void An_older_decision_delivered_late_changes_nothing(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(ListingVerificationState.Revoked, verification, Decided);
        var standing = subject.Mark();

        subject.Decide(ListingVerificationState.Verified, verification, Decided.AddMinutes(-1));

        subject.Mark().Should().Be(standing);
    }

    /// <summary>Trust names only the case when it approves the rest, so a page that dropped it would never hear.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void A_partial_approval_ends_the_wait_and_keeps_the_case(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(ListingVerificationState.None, verification, Decided);

        subject.Mark().State.Should().Be(ListingVerificationState.None);
        subject.Mark().VerificationId.Should().Be(verification);
    }

    /// <summary>Every reader is sent the revision, so it would tell a stranger when a check was decided.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void A_decision_is_not_an_edit(string kind)
    {
        var subject = AskedAbout(kind, out var verification);
        var before = subject.Revision();

        subject.Decide(ListingVerificationState.Rejected, verification, Decided);

        subject.Revision().Should().Be(before);
    }

    /// <summary>
    /// A check on a business says nothing about a person, however far it had got. Whoever holds a copy of the badge
    /// is told that it is gone.
    /// </summary>
    [Theory]
    [InlineData(null, ListingVerificationState.Pending)]
    [InlineData(ListingVerificationState.None, null)]
    [InlineData(ListingVerificationState.Verified, ListingVerificationState.Verified)]
    public void A_seller_who_changes_type_lets_go_of_the_old_check(
        ListingVerificationState? decision, ListingVerificationState? gone)
    {
        var seller = MarketplaceFixtures.Seller(kind: SellerKind.Business);
        var verification = Guid.NewGuid();
        seller.SubmitForVerification(Asked, seller.OwnerUserId, verification).IsSuccess.Should().BeTrue();

        if (decision is { } state)
        {
            seller.ApplyVerificationDecision(state, verification, "Business", null, Decided);
        }

        seller.ClearDomainEvents();

        var person = SellerIdentity.Create("Amara Obi", null, null, SellerKind.Individual).Value;
        seller.UpdateProfile(person, seller.Contact, "DE", Decided.AddDays(1), baseRevision: null)
            .IsSuccess.Should().BeTrue();

        seller.IsVerified.Should().BeFalse();
        seller.TrustMark.VerificationId.Should().BeNull("a later approval of it must not find this seller");

        seller.DomainEvents.OfType<SellerVerificationChangedDomainEvent>()
            .Select(change => (ListingVerificationState?)change.PreviousState)
            .Should().Equal(gone is null ? Array.Empty<ListingVerificationState?>() : [gone]);
    }

    /// <summary>
    /// Trust approved it before they asked (24 Dec 2026). The mark keeps that date, so that its withdrawal is never taken
    /// for an older decision, and the change is dated when the page changed.
    /// </summary>
    [Fact]
    public void A_check_passed_earlier_is_dated_by_trust_and_announced_as_of_now()
    {
        var seller = MarketplaceFixtures.Seller();
        var check = Guid.NewGuid();
        var passed = Asked.AddMonths(-8);

        seller.ApplyStandingVerification(check, "Identity", passed, Asked);
        seller.ApplyStandingVerification(check, "Identity", passed, Asked.AddDays(1));

        seller.TrustMark.Should().Be(ListingTrustMark.Verified(check, "Identity", passed));
        seller.DomainEvents.OfType<SellerVerificationChangedDomainEvent>()
            .Should().ContainSingle("asking again is no news").Which.ChangedAt.Should().Be(Asked);
    }

    // ── The two subjects ─────────────────────────────────────────────────────────────────────

    private sealed record Subject(
        Func<ListingTrustMark> Mark,
        Func<int> Revision,
        Func<Guid, Result> Ask,
        Action<ListingVerificationState, Guid, DateTimeOffset> Decide);

    private static Subject AskedAbout(string kind, out Guid verification)
    {
        verification = Guid.NewGuid();
        var subject = kind == Seller ? OfSeller() : OfListing();
        subject.Ask(verification).IsSuccess.Should().BeTrue();

        return subject;
    }

    private static Subject OfSeller()
    {
        var seller = MarketplaceFixtures.Seller(kind: SellerKind.Business);

        return new Subject(
            () => seller.TrustMark,
            () => seller.Revision,
            verification => seller.SubmitForVerification(Asked, seller.OwnerUserId, verification),
            (state, verification, at) => seller.ApplyVerificationDecision(state, verification, "Business", null, at));
    }

    private static Subject OfListing()
    {
        var listing = MarketplaceFixtures.ActiveListing();

        return new Subject(
            () => listing.TrustMark,
            () => listing.Revision,
            verification => listing.SubmitForVerification(Asked, MarketplaceFixtures.NewUserId(), verification),
            (state, verification, at) => listing.ApplyVerificationDecision(state, verification, "Organization", null, at));
    }
}
