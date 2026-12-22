using Diaspora.Modules.CommunityProgramme.Domain.Announcements;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Events;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Polls;
using Diaspora.Modules.CommunityProgramme.Domain.ValueObjects;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// What each record says once the member in it has gone, and who is told — 22 Dec 2026, PR 4b.
/// </summary>
public sealed class ProgrammeErasureDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly UserId _member = UserId.New();

    // ── Shifts ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Giving_up_a_shift_still_to_come_tells_the_organisation()
    {
        var assignment = Assignment(startsAt: Now.AddDays(3));

        assignment.Withdraw(Now).IsSuccess.Should().BeTrue();

        assignment.Status.Should().Be(VolunteerAssignmentStatus.Cancelled);
        assignment.DomainEvents.OfType<VolunteerAssignmentWithdrawnDomainEvent>().Should().ContainSingle()
            .Which.StartsAt.Should().Be(Now.AddDays(3));
    }

    /// <summary>
    /// Nobody can be found for a shift that has begun. It is closed all the same: confirming its hours later
    /// would issue a certificate to nobody.
    /// </summary>
    [Fact]
    public void A_shift_that_has_begun_is_closed_without_a_message()
    {
        var assignment = Assignment(startsAt: Now);

        assignment.Withdraw(Now).IsSuccess.Should().BeTrue();

        assignment.Status.Should().Be(VolunteerAssignmentStatus.Cancelled);
        assignment.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_shift_given_up_twice_is_announced_once()
    {
        var assignment = Assignment(startsAt: Now.AddDays(3));

        assignment.Withdraw(Now).IsSuccess.Should().BeTrue();
        assignment.Withdraw(Now).IsSuccess.Should().BeTrue();

        assignment.DomainEvents.OfType<VolunteerAssignmentWithdrawnDomainEvent>().Should().ContainSingle();
    }

    [Fact]
    public void A_shift_that_was_worked_cannot_be_given_up()
    {
        var assignment = Assignment(startsAt: Now.AddHours(1));
        assignment.CheckIn(Now).IsSuccess.Should().BeTrue();
        assignment.ConfirmHours(3.5m, UserId.New(), Now.AddHours(5)).IsSuccess.Should().BeTrue();
        assignment.ClearDomainEvents();

        assignment.Withdraw(Now).IsFailure.Should().BeTrue();

        assignment.ConfirmedHours.Should().Be(3.5m);
        assignment.DomainEvents.Should().BeEmpty();
    }

    // ── Applications ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Called off by somebody else, an applicant is told and told why. Cancelled with nobody named, it is
    /// their own act, and telling them would be a message about what they just did.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_application_called_off_is_a_decision_only_when_somebody_took_it(bool decided)
    {
        var application = Application();
        application.MoveTo(VolunteerApplicationStatus.Approved, Now, UserId.New()).IsSuccess.Should().BeTrue();
        application.ClearDomainEvents();

        application.MoveTo(
            VolunteerApplicationStatus.Cancelled, Now, decided ? UserId.Empty : null, "The organisation has closed.")
            .IsSuccess.Should().BeTrue();

        var told = application.DomainEvents.OfType<VolunteerApplicationDecidedDomainEvent>().ToList();

        if (decided)
        {
            application.DecisionReason.Should().Be("The organisation has closed.");
            told.Should().ContainSingle();
        }
        else
        {
            told.Should().BeEmpty();
        }
    }

    [Fact]
    public void An_application_forgets_its_volunteer_without_two_of_them_becoming_one()
    {
        var first = Application();
        var second = Application();

        first.ForgetVolunteer();
        second.ForgetVolunteer();

        first.VolunteerUserId.Should().NotBe(_member).And.NotBe(UserId.Empty).And.NotBe(second.VolunteerUserId);
        first.Answers.Should().BeEmpty();
        first.IdempotencyKey.Should().BeNull("the key has the member's identifier in it");
    }

    // ── Polls ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_vote_stays_a_vote_and_stops_being_anybodys()
    {
        var option = PollOptionId.New();
        var response = PollResponse.Cast(
            PollResponseId.New(), CommunityPollId.New(), _member, "fingerprint-of-the-member", [option],
            "Because of the bus.", Now, $"poll:{_member.Value:N}");

        response.ForgetVoter("nothing-to-do-with-anybody");

        response.VoterUserId.Should().BeNull();
        response.VoterFingerprint.Should().Be("nothing-to-do-with-anybody");
        response.IdempotencyKey.Should().BeNull();
        response.Selections.Should().ContainSingle().Which.OptionId.Should().Be(option);
        response.OpenResponse.Should().Be("Because of the bus.", "an open answer stays word for word (Q12)");
    }

    [Fact]
    public void Taking_somebody_off_the_list_of_people_asked_is_not_an_edit()
    {
        var other = UserId.New();
        var poll = CommunityPoll.Draft(
            CommunityPollId.New(), UserId.New(), "Who should speak?", PollVotingType.SingleChoice, PollAudience.Invited, Now).Value;
        poll.ReplaceInvitees([_member, other], Now);
        var revision = poll.Revision;

        poll.ForgetInvitee(_member).Should().BeTrue();
        poll.ForgetInvitee(_member).Should().BeFalse();

        poll.Invitees.Select(invitee => invitee.UserId).Should().Equal(other);
        poll.Revision.Should().Be(revision, "the organiser's open edit still saves");
    }

    // ── Communities ─────────────────────────────────────────────────────────────────────────

    /// <summary>An offer has two sides, and only one of them is leaving.</summary>
    [Fact]
    public void An_offer_forgets_one_side_of_it()
    {
        var owner = UserId.New();
        var made = Offer(owner, _member);
        made.Decline(Now, "I have not got the time.", "Nigerians in Leeds").IsSuccess.Should().BeTrue();

        made.ForgetMember(_member).Should().BeTrue();

        made.OfferedTo.Should().Be(UserId.Empty);
        made.DeclineReason.Should().BeNull("they wrote it");
        made.OfferedBy.Should().Be(owner);
        made.Message.Should().Be("Would you take it on?", "the owner wrote it");

        made.ForgetMember(owner).Should().BeTrue();
        made.OfferedBy.Should().Be(UserId.Empty);
        made.Message.Should().BeNull();

        made.ForgetMember(UserId.New()).Should().BeFalse();
    }

    [Fact]
    public void What_the_community_keeps_stops_saying_who_did_it()
    {
        var request = CommunityDeletionRequest.Open(
            CommunityDeletionRequestId.New(), Community(), _member, "There is nobody left in it to run it.", Now, 30).Value;
        request.ForgetRequester();
        request.RequestedBy.Should().Be(UserId.Empty);
        request.Reason.Should().Be("There is nobody left in it to run it.");

        var announcement = CommunityAnnouncement.Publish(
            CommunityAnnouncementId.New(), AnnouncementScope.Organization, Guid.NewGuid(), Guid.NewGuid(), _member,
            "Annual general meeting", "Saturday, in the hall.", null, isPinned: false, Now,
            idempotencyKey: $"announce:{_member.Value:N}").Value;
        announcement.ForgetPublisher();
        announcement.PublishedByUserId.Should().Be(UserId.Empty);
        announcement.IdempotencyKey.Should().BeNull();
        announcement.Body.Should().Be("Saturday, in the hall.");

        var opportunity = VolunteerOpportunity.Draft(
            VolunteerOpportunityId.New(), Guid.NewGuid(), _member, "Drivers", null, null, Now, $"work:{_member.Value:N}").Value;
        var revision = opportunity.Revision;
        opportunity.ForgetCreator();
        opportunity.CreatedByUserId.Should().Be(UserId.Empty);
        opportunity.IdempotencyKey.Should().BeNull();
        opportunity.Revision.Should().Be(revision, "somebody else's open edit still saves");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private VolunteerAssignment Assignment(DateTimeOffset startsAt)
    {
        var assignment = VolunteerAssignment.Create(
            VolunteerAssignmentId.New(), VolunteerApplicationId.New(), VolunteerOpportunityId.New(), Guid.NewGuid(),
            _member, null, startsAt, startsAt.AddHours(4), Now).Value;

        // Being given a shift is news of its own.
        assignment.ClearDomainEvents();

        return assignment;
    }

    private VolunteerApplication Application() =>
        VolunteerApplication.Submit(
            VolunteerApplicationId.New(), VolunteerOpportunityId.New(), Guid.NewGuid(), _member, null,
            VolunteerApplicationStatus.Pending, Now, [ApplicationAnswer.Create("Why?", "I want to help.")],
            $"apply:{_member.Value:N}").Value;

    private static CommunityOwnershipTransfer Offer(UserId owner, UserId asked) =>
        CommunityOwnershipTransfer.Offer(
            CommunityOwnershipTransferId.New(), Community(), owner, asked, "Would you take it on?", Now, expiryDays: 14).Value;

    private static CommunityAggregate Community()
    {
        var community = CommunityAggregate.Propose(
            CommunityId.New(), CommunitySlug.FromName("Nigerians in Leeds").Value, "Nigerians in Leeds",
            CommunityType.NationalDiaspora, CommunityVisibility.Public, "NG").Value;

        community.Open().IsSuccess.Should().BeTrue();

        return community;
    }
}
