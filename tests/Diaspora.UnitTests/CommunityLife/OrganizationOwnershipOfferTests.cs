using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// An offer to hand an organization over is answered once, by its date, and says nothing to anybody when
/// it ends without an answer.
/// </summary>
public sealed class OrganizationOwnershipOfferTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Deadline = Now.AddDays(14);

    private readonly OrganizationId _organization = OrganizationId.From(Guid.NewGuid());
    private readonly UserId _owner = UserId.New();
    private readonly UserId _member = UserId.New();

    [Fact]
    public void Making_one_asks_the_member_and_says_by_when()
    {
        var offer = Offer("  You know everybody here.  ");

        offer.Status.Should().Be(OwnershipOfferStatus.Offered);
        offer.IsOpenAt(Now).Should().BeTrue();
        offer.Message.Should().Be("You know everybody here.");

        offer.DomainEvents.Should().ContainSingle().Which.Should()
            .BeOfType<OrganizationOwnershipOfferedDomainEvent>().Which.Should().Match<OrganizationOwnershipOfferedDomainEvent>(
                raised => raised.OrganizationId == _organization
                    && raised.OfferedTo == _member
                    && raised.OfferedAt == Now
                    && raised.ExpiresAt == Deadline);
    }

    [Theory]
    [InlineData(true, OwnershipOfferStatus.Accepted)]
    [InlineData(false, OwnershipOfferStatus.Declined)]
    public void An_answer_is_told_to_whoever_asked_and_is_the_last_one(bool accepts, OwnershipOfferStatus answered)
    {
        var offer = Offer();
        offer.ClearDomainEvents();

        (accepts ? offer.Accept(Now.AddDays(1)) : offer.Decline(Now.AddDays(1), " Not this year. "))
            .IsSuccess.Should().BeTrue();

        offer.Status.Should().Be(answered);
        offer.AnsweredAt.Should().Be(Now.AddDays(1));
        offer.DeclineReason.Should().Be(accepts ? null : "Not this year.");

        offer.DomainEvents.Should().ContainSingle().Which.Should()
            .BeOfType<OrganizationOwnershipAnsweredDomainEvent>().Which.Should().Match<OrganizationOwnershipAnsweredDomainEvent>(
                raised => raised.OrganizationId == _organization
                    && raised.OfferedBy == _owner
                    && raised.Accepted == accepts
                    && raised.AnsweredAt == Now.AddDays(1));

        offer.ClearDomainEvents();

        offer.Accept(Now.AddDays(2)).Error.Should().Be(CommunityLifeErrors.OwnershipOfferNotOpen);
        offer.Decline(Now.AddDays(2), null).Error.Should().Be(CommunityLifeErrors.OwnershipOfferNotOpen);
        offer.Close(Now.AddDays(2)).Error.Should().Be(CommunityLifeErrors.OwnershipOfferNotOpen);

        offer.Status.Should().Be(answered);
        offer.DomainEvents.Should().BeEmpty();
    }

    /// <summary>Nothing marks it. It is over because the time has come.</summary>
    [Fact]
    public void One_that_nobody_answered_is_over_the_moment_it_runs_out()
    {
        var offer = Offer();

        offer.IsOpenAt(Deadline.AddTicks(-1)).Should().BeTrue();
        offer.IsOpenAt(Deadline).Should().BeFalse();
        offer.StatusAt(Deadline).Should().Be(OwnershipOfferStatus.Expired);

        offer.Accept(Deadline).Error.Should().Be(CommunityLifeErrors.OwnershipOfferNotOpen);
        offer.Decline(Deadline, "Too late.").Error.Should().Be(CommunityLifeErrors.OwnershipOfferNotOpen);
        offer.AnsweredAt.Should().BeNull();
    }

    [Fact]
    public void Closing_one_says_whether_it_was_taken_back_or_ran_out_and_tells_nobody()
    {
        var takenBack = Offer();
        var ranOut = Offer();
        takenBack.ClearDomainEvents();
        ranOut.ClearDomainEvents();

        takenBack.Close(Now.AddDays(1)).IsSuccess.Should().BeTrue();
        ranOut.Close(Deadline.AddDays(30)).IsSuccess.Should().BeTrue();

        takenBack.Status.Should().Be(OwnershipOfferStatus.Withdrawn);
        ranOut.Status.Should().Be(OwnershipOfferStatus.Expired);

        takenBack.DomainEvents.Should().BeEmpty();
        ranOut.DomainEvents.Should().BeEmpty();
        takenBack.AnsweredAt.Should().BeNull("nobody answered it");
    }

    /// <summary>The columns end where the clipping does, and a longer text would be refused by them.</summary>
    [Fact]
    public void What_either_of_them_writes_is_kept_as_far_as_there_is_room()
    {
        var offer = Offer(new string('a', 5000));
        offer.Decline(Now, new string('b', 5000)).IsSuccess.Should().BeTrue();

        offer.Message.Should().HaveLength(CommunityLifeLimits.MaxNoteLength);
        offer.DeclineReason.Should().HaveLength(CommunityLifeLimits.MaxNoteLength);

        Offer("   ").Message.Should().BeNull("a message of nothing but spaces is no message");
    }

    private OrganizationOwnershipOffer Offer(string? message = null) => OrganizationOwnershipOffer.Make(
        OrganizationOwnershipOfferId.From(Guid.NewGuid()),
        _organization,
        _owner,
        _member,
        message,
        Now,
        Deadline);
}
