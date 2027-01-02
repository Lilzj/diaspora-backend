using Diaspora.Contracts.Authorization;
using Diaspora.Modules.CommunityProgramme;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Errors;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Memberships;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.Platform.Authorization;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// Why somebody cannot volunteer or join (25 Dec 2026). The page shows these words, and whoever tries all the same is
/// refused with them.
/// <para>
/// What a check opens is asked over HTTP, in <c>VerifiedAccountRequirementTests</c>.
/// </para>
/// </summary>
public sealed class ProgrammeEligibilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 9, 0, 0, TimeSpan.Zero);
    private static readonly UserId Member = UserId.New();

    [Theory]
    [InlineData(VolunteerApplicationStatus.Pending, "You have already applied.")]
    [InlineData(VolunteerApplicationStatus.Waitlisted, "You are on the waiting list.")]
    [InlineData(VolunteerApplicationStatus.Approved, "You are already taking part.")]
    public void Somebody_who_has_applied_hears_where_they_stand(VolunteerApplicationStatus status, string words) =>
        ShouldRefuse(Work(), Application(status), CommunityProgrammeErrorCodes.AlreadyApplied, words);

    [Theory]
    [InlineData(VolunteerOpportunityStatus.Draft, "This opportunity has not opened yet.")]
    [InlineData(VolunteerOpportunityStatus.Closed, "This opportunity has closed to new applications.")]
    [InlineData(VolunteerOpportunityStatus.Completed, "This opportunity has finished.")]
    [InlineData(VolunteerOpportunityStatus.Cancelled, "This opportunity was cancelled.")]
    public void Work_that_takes_nobody_says_what_became_of_it(VolunteerOpportunityStatus status, string words) =>
        ShouldRefuse(Work(status), null, CommunityProgrammeErrorCodes.OpportunityNotOpen, words);

    [Fact]
    public void Once_the_deadline_has_passed_that_is_the_reason() =>
        ShouldRefuse(
            Work(deadline: Now),
            null,
            CommunityProgrammeErrorCodes.ApplicationDeadlinePassed,
            "The deadline for applying has passed.");

    [Fact]
    public void Somebody_who_withdrew_can_apply_again() =>
        new VolunteerEligibilityService(Subject(verified: true), new FakeClock(Now))
            .Refusal(Work(), Organizations.Called(null), Application(VolunteerApplicationStatus.Withdrawn), Member)
            .Should().BeNull();

    /// <summary>It does not say which of them it is, and comes after what the opportunity itself says.</summary>
    [Theory]
    [InlineData("Suspended")]
    [InlineData("Archived")]
    [InlineData("Deleted")]
    public void Nobody_applies_while_the_organization_is_away(string state)
    {
        ShouldRefuse(
            Work(minimumAge: 18),
            null,
            CommunityProgrammeErrorCodes.OrganizationNotActive,
            "This organization is not active at the moment, so nobody can apply to help it.",
            state,
            verified: false);
        ShouldRefuse(
            Work(VolunteerOpportunityStatus.Closed),
            null,
            CommunityProgrammeErrorCodes.OpportunityNotOpen,
            "This opportunity has closed to new applications.",
            state);
        ShouldRefuse(
            Work(),
            Application(VolunteerApplicationStatus.Pending),
            CommunityProgrammeErrorCodes.AlreadyApplied,
            "You have already applied.",
            state);
    }

    [Theory]
    [InlineData("Draft")]
    [InlineData("Submitted")]
    public void One_that_is_being_put_together_takes_them(string state) =>
        new VolunteerEligibilityService(Subject(verified: true), new FakeClock(Now))
            .Refusal(Work(), Organizations.Called(state), null, Member).Should().BeNull();

    /// <summary>What the member already has is not something they still need.</summary>
    [Fact]
    public void A_membership_names_only_what_is_still_needed()
    {
        var tier = MembershipTier.Create(
            MembershipTierId.New(),
            "Member",
            description: null,
            price: null,
            BillingPeriod.Yearly,
            capacity: null,
            isRecommended: false,
            sortOrder: 0,
            requirements:
            [
                Requirement("A verified account", MembershipRequirementKind.Verification, 0),
                Requirement("An invitation", MembershipRequirementKind.Invitation, 1),
                Requirement("A home in London", MembershipRequirementKind.Residency, 2)
            ]);

        var unmet = new MembershipEligibilityEvaluator(Subject(verified: true)).Unmet(tier, holdsInvitation: false);

        CommunityProgrammeErrors.RequirementsNotMet(unmet.Select(requirement => requirement.Label))
            .Description.Should().Be(
                "You do not meet this tier's requirements yet. Still needed: An invitation; A home in London.");
    }

    private static void ShouldRefuse(
        VolunteerOpportunity work,
        VolunteerApplication? application,
        string code,
        string words,
        string? state = null,
        bool verified = true)
    {
        var refusal = new VolunteerEligibilityService(Subject(verified), new FakeClock(Now))
            .Refusal(work, Organizations.Called(state), application, Member);

        refusal!.Code.Should().Be(code);
        refusal.Description.Should().Be(words);
    }

    private static IAuthorizationSubjectAccessor Subject(bool verified)
    {
        var subjects = Substitute.For<IAuthorizationSubjectAccessor>();
        subjects.Current.Returns(new AuthorizationSubject(
            verified ? AccessTier.Verified : AccessTier.Limited, "CommunityUser", IsStaff: false, IsRestricted: false));

        return subjects;
    }

    private static VolunteerOpportunity Work(
        VolunteerOpportunityStatus status = VolunteerOpportunityStatus.Published,
        DateTimeOffset? deadline = null,
        int? minimumAge = null)
    {
        var work = VolunteerOpportunity.Draft(
            VolunteerOpportunityId.New(), Guid.NewGuid(), UserId.New(), "Foodbank stewards", null, null, Now).Value;

        work.Describe(null, null, null, null, null, null, null, null, null, deadline, minimumAge, null, Now);

        if (status != VolunteerOpportunityStatus.Draft)
        {
            work.MoveTo(VolunteerOpportunityStatus.Published, Now).IsSuccess.Should().BeTrue();
            work.MoveTo(status, Now).IsSuccess.Should().BeTrue();
        }

        return work;
    }

    private static VolunteerApplication Application(VolunteerApplicationStatus status)
    {
        var application = VolunteerApplication.Submit(
            VolunteerApplicationId.New(),
            VolunteerOpportunityId.New(),
            Guid.NewGuid(),
            Member,
            shiftId: null,
            VolunteerApplicationStatus.Pending,
            Now).Value;

        application.MoveTo(status, Now).IsSuccess.Should().BeTrue();

        return application;
    }

    private static TierRequirement Requirement(string label, MembershipRequirementKind kind, int sortOrder) =>
        TierRequirement.Create(
            Guid.NewGuid(), label, description: null, kind, actionRoute: null, minimumAge: null, sortOrder);
}
