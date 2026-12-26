using Diaspora.Modules.Housing.Domain;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>
/// Which of Trust's decisions a landlord and a property take — 22 Dec 2026. Both keep the same mark by the same
/// rules, so every rule is asked of both.
/// </summary>
public sealed class HousingVerificationDecisionTests
{
    private const string Landlord = "landlord";
    private const string Property = "property";

    private static readonly DateTimeOffset Asked = HousingFixtures.Now;
    private static readonly DateTimeOffset Decided = Asked.AddDays(2);

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void A_decision_is_dated_when_trust_made_it(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Verified, verification, Decided);

        subject.Mark().Should().Be(
            HousingTrustMark.FromOutcome(HousingVerificationState.Verified, verification, "Business", Decided, null));
        subject.Announced().Should().ContainSingle().Which.ChangedAt.Should().Be(Decided);
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void An_older_decision_delivered_late_changes_nothing(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Revoked, verification, Decided);
        var standing = subject.Mark();

        subject.Decide(HousingVerificationState.Verified, verification, Decided.AddMinutes(-1));

        subject.Mark().Should().Be(standing);
        subject.Announced().Should().ContainSingle();
    }

    /// <summary>Until Trust answers, the mark holds the time of asking, by a clock that need not agree with Trust's.</summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void The_moment_of_asking_never_makes_a_decision_too_old(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Verified, verification, Asked.AddSeconds(-1));

        subject.Mark().IsVerified.Should().BeTrue();
    }

    /// <summary>So that a refusal between the two approvals, delivered last, does not undo the second.</summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void A_second_approval_moves_the_date_and_is_not_announced_again(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Verified, verification, Decided);
        subject.Decide(HousingVerificationState.Verified, verification, Decided.AddDays(2));
        subject.Decide(HousingVerificationState.Rejected, verification, Decided.AddDays(1));

        subject.Mark().IsVerified.Should().BeTrue();
        subject.Mark().DecidedAt.Should().Be(Decided.AddDays(2));
        subject.Announced().Should().ContainSingle();
    }

    /// <summary>Every reader of a home is sent this time, so it would tell a stranger when a check was refused.</summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void A_decision_is_not_an_edit(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Rejected, verification, Decided);

        subject.Modified().Should().Be(Asked);
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void Only_a_different_case_replaces_the_one_being_waited_for(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Ask(verification).Error.Should().Be(HousingErrors.VerificationAlreadyPending);

        var another = Guid.NewGuid();
        subject.Ask(another).IsSuccess.Should().BeTrue();
        subject.Mark().Should().Be(HousingTrustMark.Submitted(another, Asked));
    }

    /// <summary>
    /// The check that stands may have been approved long before the page hears of it (24 Dec 2026). The mark keeps Trust's
    /// date, so that its withdrawal is never taken for an older decision. The change is dated now: a notice that is as old
    /// as the check would have run out unread.
    /// </summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void A_check_passed_earlier_is_dated_by_trust_and_announced_as_of_now(string kind)
    {
        var subject = AskedAbout(kind, out var check);
        var passed = Asked.AddMonths(-8);

        subject.Page.ApplyStandingVerification(check, "Identity", passed, Asked);
        subject.Page.ApplyStandingVerification(check, "Identity", passed, Asked.AddDays(1));

        subject.Mark().Should().Be(
            HousingTrustMark.FromOutcome(HousingVerificationState.Verified, check, "Identity", passed, null));
        subject.Announced().Should().ContainSingle("asking again is no news").Which.ChangedAt.Should().Be(Asked);
    }

    // ── A page with a badge is checked again (24 Dec 2026) ───────────────────────────────────

    /// <summary>The owner decided so: the check that gave the badge still stands.</summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void It_keeps_its_badge_while_another_check_is_open(string kind)
    {
        var subject = Verified(kind);
        var (mark, modified) = (subject.Mark(), subject.Modified());
        var second = Guid.NewGuid();

        subject.Ask(second).IsSuccess.Should().BeTrue();

        subject.Mark().Should().Be(mark);
        subject.Modified().Should().Be(modified, "readers are sent this time, and nothing they see has changed");
        subject.AskWhileItIsOpen(second).Error.Should().Be(HousingErrors.VerificationAlreadyPending);
    }

    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void Its_badge_moves_to_the_check_that_is_left_without_a_word(string kind)
    {
        var subject = Verified(kind);
        var left = Guid.NewGuid();
        var announced = subject.Announced().Count();

        subject.Page.ApplyStandingVerification(left, "Business", Decided.AddDays(1), Decided.AddDays(9));

        subject.Mark().Should().Be(HousingTrustMark.FromOutcome(
            HousingVerificationState.Verified, left, "Business", Decided.AddDays(1), null));
        subject.Announced().Should().HaveCount(announced, "a reader sees the same badge");
    }

    /// <summary>Trust opens a case only when the last one has its answer, so this news is older, whatever its date.</summary>
    [Theory]
    [InlineData(Landlord)]
    [InlineData(Property)]
    public void News_of_an_earlier_check_does_not_end_the_wait_for_this_one(string kind)
    {
        var subject = AskedAbout(kind, out var verification);

        subject.Decide(HousingVerificationState.Rejected, Guid.NewGuid(), Decided);

        subject.Mark().Should().Be(HousingTrustMark.Submitted(verification, Asked));
    }

    // ── The two subjects ─────────────────────────────────────────────────────────────────────

    /// <param name="Page">The page itself.</param>
    /// <param name="Modified">When it was last edited.</param>
    /// <param name="Ask">Records an ask that opened this case.</param>
    /// <param name="AskWhileItIsOpen">Records an ask that Trust answered with this case, which was open already.</param>
    /// <param name="Announced">Every change of its badge that was announced.</param>
    private sealed record Subject(
        ICheckedPage Page,
        Func<DateTimeOffset?> Modified,
        Func<Guid, Result> Ask,
        Func<Guid, Result> AskWhileItIsOpen,
        Func<IEnumerable<HousingVerificationChangedDomainEvent>> Announced)
    {
        public HousingTrustMark Mark() => Page.TrustMark;

        public void Decide(HousingVerificationState state, Guid verification, DateTimeOffset at) =>
            Page.ApplyVerificationOutcome(state, verification, "Business", null, at);
    }

    private static Subject Verified(string kind)
    {
        var subject = AskedAbout(kind, out var verification);
        subject.Decide(HousingVerificationState.Verified, verification, Decided);

        return subject;
    }

    private static Subject AskedAbout(string kind, out Guid verification)
    {
        verification = Guid.NewGuid();
        var subject = kind == Landlord ? OfLandlord() : OfProperty();
        subject.Ask(verification).IsSuccess.Should().BeTrue();

        return subject;
    }

    private static Subject OfLandlord()
    {
        var landlord = HousingFixtures.Landlord(LandlordKind.EstateAgent);

        return new Subject(
            landlord,
            () => landlord.ModifiedAt,
            verification => landlord.SubmitForVerification(verification, landlord.OwnerUserId, Asked),
            verification => landlord.SubmitForVerification(verification, landlord.OwnerUserId, Asked, isDuplicate: true),
            () => landlord.DomainEvents.OfType<HousingVerificationChangedDomainEvent>());
    }

    private static Subject OfProperty()
    {
        var listing = HousingFixtures.PublishedListing();

        return new Subject(
            listing,
            () => listing.ModifiedAt,
            verification => listing.SubmitForVerification(verification, HousingFixtures.NewUserId(), Asked),
            verification => listing.SubmitForVerification(
                verification, HousingFixtures.NewUserId(), Asked, isDuplicate: true),
            () => listing.DomainEvents.OfType<HousingVerificationChangedDomainEvent>());
    }
}
