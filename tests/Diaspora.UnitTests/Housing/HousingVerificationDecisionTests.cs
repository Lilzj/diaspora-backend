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
    /// Trust approved it before they asked (24 Dec 2026). The mark keeps that date, so that its withdrawal is never taken
    /// for an older decision. The change is dated now: a notice that is as old as the check would have run out unread.
    /// </summary>
    [Fact]
    public void A_check_passed_earlier_is_dated_by_trust_and_announced_as_of_now()
    {
        var landlord = HousingFixtures.Landlord();
        var check = Guid.NewGuid();
        var passed = Asked.AddMonths(-8);

        landlord.ApplyStandingVerification(check, "Identity", passed, Asked);
        landlord.ApplyStandingVerification(check, "Identity", passed, Asked.AddDays(1));

        landlord.TrustMark.Should().Be(
            HousingTrustMark.FromOutcome(HousingVerificationState.Verified, check, "Identity", passed, null));
        landlord.DomainEvents.OfType<HousingVerificationChangedDomainEvent>()
            .Should().ContainSingle("asking again is no news").Which.ChangedAt.Should().Be(Asked);
    }

    // ── The two subjects ─────────────────────────────────────────────────────────────────────

    private sealed record Subject(
        Func<HousingTrustMark> Mark,
        Func<DateTimeOffset?> Modified,
        Func<Guid, Result> Ask,
        Action<HousingVerificationState, Guid, DateTimeOffset> Decide,
        Func<IEnumerable<HousingVerificationChangedDomainEvent>> Announced);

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
            () => landlord.TrustMark,
            () => landlord.ModifiedAt,
            verification => landlord.SubmitForVerification(verification, landlord.OwnerUserId, Asked),
            (state, verification, at) => landlord.ApplyVerificationOutcome(state, verification, "Business", null, at),
            () => landlord.DomainEvents.OfType<HousingVerificationChangedDomainEvent>());
    }

    private static Subject OfProperty()
    {
        var listing = HousingFixtures.PublishedListing();

        return new Subject(
            () => listing.TrustMark,
            () => listing.ModifiedAt,
            verification => listing.SubmitForVerification(verification, HousingFixtures.NewUserId(), Asked),
            (state, verification, at) => listing.ApplyVerificationOutcome(state, verification, "Business", null, at),
            () => listing.DomainEvents.OfType<HousingVerificationChangedDomainEvent>());
    }
}
