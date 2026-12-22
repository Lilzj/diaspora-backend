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
/// Undoing a removal — 22 Dec 2026. Until then the status machine allowed it and nothing did it, so
/// somebody removed by mistake was shut out for good.
/// </summary>
public sealed class MembershipRestoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Somebody_brought_back_is_what_they_were_before_the_removal()
    {
        var administrator = UserId.New();
        var membership = Opened(MembershipStatus.Active, MembershipRole.Organizer);
        membership.Remove(Guid.NewGuid(), Now.AddDays(1), administrator, "By mistake.")
            .IsSuccess.Should().BeTrue();
        membership.ClearDomainEvents();

        membership.Restore(Guid.NewGuid(), Now.AddDays(2), administrator, renewalMonths: 12)
            .IsSuccess.Should().BeTrue();

        membership.Status.Should().Be(MembershipStatus.Active);
        membership.Role.Should().Be(MembershipRole.Organizer);
        membership.JoinedAt.Should().Be(Now, "they joined when they first joined");
        membership.EndedAt.Should().BeNull();
        membership.RenewsAt.Should().Be(Now.AddDays(2).AddMonths(12));

        membership.History.Select(entry => entry.Status).Should().Equal(
            MembershipStatus.Active, MembershipStatus.Removed, MembershipStatus.Active);
        membership.History[^1].ChangedBy.Should().Be(administrator);

        // The counters and every notice are worked out from this, so it has to say where they came from.
        var moved = membership.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<OrganizationMembershipStatusChangedDomainEvent>().Subject;

        moved.PreviousStatus.Should().Be(MembershipStatus.Removed);
        moved.CurrentStatus.Should().Be(MembershipStatus.Active);
        moved.Role.Should().Be(MembershipRole.Organizer);
    }

    /// <summary>
    /// <b>Somebody who left most of all.</b> The machine lets a departure return to active, because an
    /// open organization admits whoever asks, so only this refusal stops an administrator from
    /// enrolling somebody who had walked away.
    /// </summary>
    [Theory]
    [InlineData(MembershipStatus.Left)]
    [InlineData(MembershipStatus.Lapsed)]
    [InlineData(MembershipStatus.Active)]
    [InlineData(MembershipStatus.Requested)]
    [InlineData(MembershipStatus.Invited)]
    [InlineData(MembershipStatus.Rejected)]
    public void Nobody_else_can_be_brought_back(MembershipStatus status)
    {
        var membership = In(status);
        var revision = membership.Revision;

        membership.Restore(Guid.NewGuid(), Now.AddDays(2), UserId.New())
            .Error.Should().Be(CommunityLifeErrors.MembershipNotRemoved);

        membership.Status.Should().Be(status);
        membership.Revision.Should().Be(revision);
    }

    [Fact]
    public void An_owner_cannot_be_removed_by_another_owner()
    {
        var membership = Opened(MembershipStatus.Active, MembershipRole.Owner);

        membership.Remove(Guid.NewGuid(), Now.AddDays(1), UserId.New(), reason: null)
            .Error.Should().Be(CommunityLifeErrors.OwnerCannotBeRemoved);

        membership.Status.Should().Be(MembershipStatus.Active);
    }

    /// <summary>A membership that got to a status the way a real one does.</summary>
    private static OrganizationMembership In(MembershipStatus status)
    {
        if (status is MembershipStatus.Active or MembershipStatus.Requested or MembershipStatus.Invited)
        {
            return Opened(status, MembershipRole.Member);
        }

        var membership = Opened(
            status == MembershipStatus.Rejected ? MembershipStatus.Requested : MembershipStatus.Active,
            MembershipRole.Member);

        membership.MoveTo(status, Guid.NewGuid(), Now.AddDays(1)).IsSuccess.Should().BeTrue();

        return membership;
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
