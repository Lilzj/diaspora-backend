using Diaspora.Modules.Marketplace.Domain;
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
    /// The check that stands may have been approved long before the page hears of it (24 Dec 2026). The mark keeps Trust's
    /// date, so that its withdrawal is never taken for an older decision, and the change is dated when the page changed.
    /// </summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void A_check_passed_earlier_is_dated_by_trust_and_announced_as_of_now(string kind)
    {
        var subject = AskedAbout(kind, out var check);
        var passed = Asked.AddMonths(-8);

        subject.Page.ApplyStandingVerification(check, "Identity", passed, Asked);
        subject.Page.ApplyStandingVerification(check, "Identity", passed, Asked.AddDays(1));

        subject.Mark().Should().Be(ListingTrustMark.Verified(check, "Identity", passed));
        subject.Announced().Should().ContainSingle("asking again is no news").Which.Should().Be(Asked);
    }

    // ── A page with a badge is checked again (24 Dec 2026) ───────────────────────────────────

    /// <summary>The owner decided so: the check that gave the badge still stands.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void It_keeps_its_badge_while_another_check_is_open(string kind)
    {
        var subject = Verified(kind);
        var (mark, revision) = (subject.Mark(), subject.Revision());
        var second = Guid.NewGuid();

        subject.Ask(second).IsSuccess.Should().BeTrue();

        subject.Mark().Should().Be(mark);
        subject.Revision().Should().Be(revision, "readers are sent it, and nothing they see has changed");
        subject.AskWhileItIsOpen(second).Error.Should().Be(MarketplaceErrors.VerificationAlreadyPending);
    }

    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void Its_badge_moves_to_the_check_that_is_left_without_a_word(string kind)
    {
        var subject = Verified(kind);
        var left = Guid.NewGuid();
        var announced = subject.Announced().Count();

        subject.Page.ApplyStandingVerification(left, "Business", Decided.AddDays(1), Decided.AddDays(9));

        subject.Mark().Should().Be(ListingTrustMark.Verified(left, "Business", Decided.AddDays(1)));
        subject.Announced().Should().HaveCount(announced, "a reader sees the same badge");
    }

    /// <summary>Trust opens a case only when the last one has its answer, so this news is older, whatever its date.</summary>
    [Theory]
    [InlineData(Seller)]
    [InlineData(Listing)]
    public void News_of_an_earlier_check_does_not_end_the_wait_for_this_one(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(ListingVerificationState.Rejected, Guid.NewGuid(), Decided);

        subject.Mark().Should().Be(ListingTrustMark.Pending(Asked, verification));
    }

    // ── The two subjects ─────────────────────────────────────────────────────────────────────

    /// <param name="Page">The page itself.</param>
    /// <param name="Revision">How often it was edited.</param>
    /// <param name="Ask">Records an ask that opened this case.</param>
    /// <param name="AskWhileItIsOpen">Records an ask that Trust answered with this case, which was open already.</param>
    /// <param name="Announced">When each change of its badge was announced to have happened.</param>
    private sealed record Subject(
        ICheckedPage Page,
        Func<int> Revision,
        Func<Guid, Result> Ask,
        Func<Guid, Result> AskWhileItIsOpen,
        Func<IEnumerable<DateTimeOffset>> Announced)
    {
        public ListingTrustMark Mark() => Page.TrustMark;

        public void Decide(ListingVerificationState state, Guid verification, DateTimeOffset at) =>
            Page.ApplyVerificationDecision(state, verification, "Business", null, at).IsSuccess.Should().BeTrue();
    }

    private static Subject Verified(string kind)
    {
        var subject = AskedAbout(kind, out var verification);
        subject.Decide(ListingVerificationState.Verified, verification, Decided);

        return subject;
    }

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
            seller,
            () => seller.Revision,
            verification => seller.SubmitForVerification(Asked, seller.OwnerUserId, verification),
            verification => seller.SubmitForVerification(Asked, seller.OwnerUserId, verification, isDuplicate: true),
            () => seller.DomainEvents.OfType<SellerVerificationChangedDomainEvent>().Select(told => told.ChangedAt));
    }

    private static Subject OfListing()
    {
        var listing = MarketplaceFixtures.ActiveListing();

        return new Subject(
            listing,
            () => listing.Revision,
            verification => listing.SubmitForVerification(Asked, MarketplaceFixtures.NewUserId(), verification),
            verification => listing.SubmitForVerification(
                Asked, MarketplaceFixtures.NewUserId(), verification, isDuplicate: true),
            () => listing.DomainEvents.OfType<ListingVerificationChangedDomainEvent>().Select(told => told.ChangedAt));
    }
}
