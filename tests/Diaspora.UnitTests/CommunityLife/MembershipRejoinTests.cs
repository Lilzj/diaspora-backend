using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// The role somebody comes back to an organization in — 22 Dec 2026.
/// <para>
/// Joining again reopened the old membership with the old role still on it. Nobody who left could
/// reach that, because leaving was itself refused. Once it worked, an administrator could walk out
/// of an open organization and straight back in to run it.
/// </para>
/// </summary>
public sealed class MembershipRejoinTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    /// <summary>An open organization admits at once; one that vets its members queues the request.</summary>
    [Theory]
    [InlineData(MembershipStatus.Active)]
    [InlineData(MembershipStatus.Requested)]
    public void Somebody_who_left_comes_back_in_the_role_the_policy_gives(MembershipStatus target)
    {
        var membership = Opened(MembershipStatus.Active, MembershipRole.Administrator);
        membership.Leave(Guid.NewGuid(), Now.AddDays(1)).IsSuccess.Should().BeTrue();
        membership.ClearDomainEvents();

        membership.Rejoin(target, MembershipRole.Member, Guid.NewGuid(), Now.AddDays(2))
            .IsSuccess.Should().BeTrue();

        membership.Status.Should().Be(target);
        membership.Role.Should().Be(MembershipRole.Member);

        // One move, and both records of it carry the new role. The administrator count settles from
        // the event, so an event that still said Administrator would count them as one.
        membership.History[^1].Status.Should().Be(target);
        membership.History[^1].Role.Should().Be(MembershipRole.Member);
        membership.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<OrganizationMembershipStatusChangedDomainEvent>()
            .Which.Role.Should().Be(MembershipRole.Member);
    }

    /// <summary>
    /// An invitation names the role it offers. Once it is declined, that role must not be waiting for
    /// whoever approves an ordinary request later.
    /// </summary>
    [Fact]
    public void A_declined_invitation_does_not_leave_its_role_for_a_later_request()
    {
        var membership = Opened(MembershipStatus.Invited, MembershipRole.Administrator);
        membership.Reject(Guid.NewGuid(), Now.AddDays(1), membership.MemberUserId, reason: null)
            .IsSuccess.Should().BeTrue();

        membership.Rejoin(
                MembershipStatus.Requested, MembershipRole.Member, Guid.NewGuid(), Now.AddDays(2))
            .IsSuccess.Should().BeTrue();
        membership.Approve(Guid.NewGuid(), Now.AddDays(3), UserId.New()).IsSuccess.Should().BeTrue();

        membership.Role.Should().Be(
            MembershipRole.Member, "what was approved was a request to be a member");
    }

    [Fact]
    public void A_lapsed_membership_resumes_as_it_was()
    {
        var membership = Opened(MembershipStatus.Active, MembershipRole.Owner);
        membership.MoveTo(MembershipStatus.Lapsed, Guid.NewGuid(), Now.AddDays(1))
            .IsSuccess.Should().BeTrue();

        membership.Rejoin(
                MembershipStatus.Active, MembershipRole.Member, Guid.NewGuid(), Now.AddDays(2))
            .IsSuccess.Should().BeTrue();

        membership.Role.Should().Be(
            MembershipRole.Owner, "an owner who came back as a member would leave nobody to run it");
    }

    [Fact]
    public void A_return_that_is_refused_changes_nothing()
    {
        var membership = Opened(MembershipStatus.Invited, MembershipRole.Organizer);
        membership.Reject(Guid.NewGuid(), Now.AddDays(1), membership.MemberUserId, reason: null)
            .IsSuccess.Should().BeTrue();

        var revision = membership.Revision;

        var refused = membership.Rejoin(
            MembershipStatus.Active, MembershipRole.Member, Guid.NewGuid(), Now.AddDays(2));

        refused.Error.Should().Be(CommunityLifeErrors.MembershipTransitionInvalid);
        membership.Status.Should().Be(MembershipStatus.Rejected);
        membership.Role.Should().Be(MembershipRole.Organizer);
        membership.Revision.Should().Be(revision);
        membership.History.Should().HaveCount(2, "the invitation and the refusal of it");
    }

    private static OrganizationMembership Opened(MembershipStatus status, MembershipRole role) =>
        OrganizationMembership.Open(
            OrganizationMembershipId.New(),
            OrganizationId.New(),
            UserId.New(),
            status,
            role,
            Guid.NewGuid(),
            Now).Value;
}
