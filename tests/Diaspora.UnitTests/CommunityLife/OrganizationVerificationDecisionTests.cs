using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>Which of Trust's decisions an organisation takes — 22 Dec 2026.</summary>
public sealed class OrganizationVerificationDecisionTests
{
    private static readonly DateTimeOffset Asked = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Decided = Asked.AddDays(2);
    private static readonly Guid Verification = Guid.NewGuid();

    [Fact]
    public void A_decision_is_dated_when_trust_made_it()
    {
        var organization = AskedAbout();

        Decide(organization, OrganizationVerificationState.Verified, Decided);

        organization.TrustMark.Should().Be(CommunityLifeTrustMark.FromOutcome(
            OrganizationVerificationState.Verified, Verification, "Organization", Decided, null));
        Announced(organization).Should().ContainSingle().Which.ChangedAt.Should().Be(Decided);
    }

    [Fact]
    public void An_older_decision_delivered_late_changes_nothing()
    {
        var organization = AskedAbout();

        Decide(organization, OrganizationVerificationState.Revoked, Decided);
        var standing = organization.TrustMark;

        Decide(organization, OrganizationVerificationState.Verified, Decided.AddMinutes(-1));

        organization.TrustMark.Should().Be(standing);
        Announced(organization).Should().ContainSingle();
    }

    /// <summary>Until Trust answers, the mark holds the time of asking, by a clock that need not agree with Trust's.</summary>
    [Fact]
    public void The_moment_of_asking_never_makes_a_decision_too_old()
    {
        var organization = AskedAbout();

        Decide(organization, OrganizationVerificationState.Verified, Asked.AddSeconds(-1));

        organization.TrustMark.IsVerified.Should().BeTrue();
    }

    /// <summary>So that a refusal between the two approvals, delivered last, does not undo the second.</summary>
    [Fact]
    public void A_second_approval_moves_the_date_and_is_not_announced_again()
    {
        var organization = AskedAbout();

        Decide(organization, OrganizationVerificationState.Verified, Decided);
        Decide(organization, OrganizationVerificationState.Verified, Decided.AddDays(2));
        Decide(organization, OrganizationVerificationState.Rejected, Decided.AddDays(1));

        organization.TrustMark.IsVerified.Should().BeTrue();
        organization.TrustMark.DecidedAt.Should().Be(Decided.AddDays(2));
        Announced(organization).Should().ContainSingle();
    }

    [Fact]
    public void A_decision_is_not_an_edit()
    {
        var organization = AskedAbout();

        Decide(organization, OrganizationVerificationState.Rejected, Decided);

        organization.ModifiedAt.Should().Be(Asked);
    }

    [Fact]
    public void Only_a_different_case_replaces_the_one_being_waited_for()
    {
        var organization = AskedAbout();

        organization.SubmitForVerification(Verification, organization.CreatedByUserId, Asked)
            .Error.Should().Be(CommunityLifeErrors.VerificationAlreadyPending);

        var another = Guid.NewGuid();
        organization.SubmitForVerification(another, organization.CreatedByUserId, Asked).IsSuccess.Should().BeTrue();
        organization.TrustMark.Should().Be(CommunityLifeTrustMark.Submitted(another, Asked));
    }

    // ── One with a badge is checked again (24 Dec 2026) ──────────────────────────────────────

    /// <summary>The owner decided so: the check that gave the badge still stands.</summary>
    [Fact]
    public void It_keeps_its_badge_while_another_check_is_open()
    {
        var organization = AskedAbout();
        Decide(organization, OrganizationVerificationState.Verified, Decided);
        var (mark, modified) = (organization.TrustMark, organization.ModifiedAt);
        var second = Guid.NewGuid();

        organization.SubmitForVerification(second, organization.CreatedByUserId, Decided.AddDays(1))
            .IsSuccess.Should().BeTrue();

        organization.TrustMark.Should().Be(mark);
        organization.ModifiedAt.Should().Be(modified, "readers are sent this time, and nothing they see has changed");
        organization.SubmitForVerification(
                second, organization.CreatedByUserId, Decided.AddDays(2), isDuplicate: true)
            .Error.Should().Be(CommunityLifeErrors.VerificationAlreadyPending);
    }

    /// <summary>The mark keeps the date Trust gave the check, and a change is announced as of when the page changed.</summary>
    [Fact]
    public void Its_badge_moves_to_the_check_that_is_left_without_a_word()
    {
        var organization = AskedAbout();
        var left = Guid.NewGuid();

        organization.ApplyStandingVerification(Verification, "Organization", Decided, Decided.AddDays(1));
        organization.ApplyStandingVerification(left, "Organization", Decided.AddDays(3), Decided.AddDays(9));

        organization.TrustMark.Should().Be(CommunityLifeTrustMark.FromOutcome(
            OrganizationVerificationState.Verified, left, "Organization", Decided.AddDays(3), null));
        Announced(organization).Should().ContainSingle("a reader sees the same badge")
            .Which.ChangedAt.Should().Be(Decided.AddDays(1));
    }

    /// <summary>Trust opens a case only when the last one has its answer, so this news is older, whatever its date.</summary>
    [Fact]
    public void News_of_an_earlier_check_does_not_end_the_wait_for_this_one()
    {
        var organization = AskedAbout();

        organization.ApplyVerificationOutcome(
            OrganizationVerificationState.Rejected, Guid.NewGuid(), badge: null, "Too blurred to read.", Decided);

        organization.TrustMark.Should().Be(CommunityLifeTrustMark.Submitted(Verification, Asked));
    }

    private static void Decide(Organization organization, OrganizationVerificationState state, DateTimeOffset at) =>
        organization.ApplyVerificationOutcome(state, Verification, "Organization", null, at);

    private static IEnumerable<OrganizationVerificationChangedDomainEvent> Announced(Organization organization) =>
        organization.DomainEvents.OfType<OrganizationVerificationChangedDomainEvent>();

    private static Organization AskedAbout()
    {
        var organization = Organization.Draft(
            OrganizationId.From(Guid.NewGuid()),
            UserId.From(Guid.NewGuid()),
            OrganizationName.Create("Yaba Nigerian Association").Value,
            CommunityLifeSlug.Create("yaba-nigerian-association").Value,
            CommunityLifeDescription.Create("A community body.").Value,
            "place-of-worship",
            CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
            Asked).Value;

        organization.SubmitForVerification(Verification, organization.CreatedByUserId, Asked).IsSuccess.Should().BeTrue();

        return organization;
    }
}
