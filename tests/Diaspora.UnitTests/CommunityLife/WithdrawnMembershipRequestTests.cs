using System.Globalization;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// Taking back a request to join before it is answered, and who counts as asking again — 24 Dec 2026. Until then
/// somebody who had asked could only wait.
/// </summary>
public sealed class WithdrawnMembershipRequestTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_waiting_request_is_taken_back_with_what_was_written_in_it()
    {
        var membership = Opened(MembershipStatus.Requested, message: "My mother was a member.");

        membership.WithdrawRequest(Guid.NewGuid(), Now.AddHours(1)).IsSuccess.Should().BeTrue();

        membership.Status.Should().Be(MembershipStatus.Left);
        membership.RequestMessage.Should().BeNull();
        membership.EndedAt.Should().Be(Now.AddHours(1));
        membership.History.Select(entry => entry.Status).Should().Equal(
            MembershipStatus.Requested, MembershipStatus.Left);
    }

    /// <summary>
    /// Whatever the answer was, it stands. Otherwise taking back a request that had just been approved would end
    /// the membership, and an owner would have a way out that <see cref="OrganizationMembership.Leave"/> refuses.
    /// </summary>
    [Theory]
    [InlineData(MembershipStatus.Invited)]
    [InlineData(MembershipStatus.Active)]
    [InlineData(MembershipStatus.Rejected)]
    [InlineData(MembershipStatus.Left)]
    [InlineData(MembershipStatus.Removed)]
    [InlineData(MembershipStatus.Lapsed)]
    public void Nothing_but_a_waiting_request_is_taken_back(MembershipStatus status)
    {
        var membership = Opened(status switch
        {
            MembershipStatus.Invited => MembershipStatus.Invited,
            MembershipStatus.Rejected => MembershipStatus.Requested,
            _ => MembershipStatus.Active
        });

        membership.MoveTo(status, Guid.NewGuid(), Now.AddHours(1)).IsSuccess.Should().BeTrue();

        var revision = membership.Revision;
        var steps = membership.History.Count;

        membership.WithdrawRequest(Guid.NewGuid(), Now.AddHours(2)).Error
            .Should().Be(CommunityLifeErrors.MembershipRequestAnswered);

        membership.Status.Should().Be(status);
        membership.Revision.Should().Be(revision);
        membership.History.Should().HaveCount(steps);
    }

    /// <summary>
    /// Each step is a status and the hour it was reached. Only somebody who took their last request back, with
    /// no answer in between, is asking again, and only for a day.
    /// </summary>
    [Theory]
    [InlineData("Requested@0", false)]
    [InlineData("Requested@0 Left@1 Requested@2", true)]
    [InlineData("Requested@0 Left@1 Requested@2 Left@3 Requested@4", true)]
    [InlineData("Requested@0 Left@1 Requested@24", true)]
    [InlineData("Requested@0 Left@1 Requested@25", false)]

    // It waited for longer than a day before they took it back. The day starts when they do.
    [InlineData("Requested@0 Left@30 Requested@31", true)]

    // Somebody answered them.
    [InlineData("Requested@0 Rejected@1 Requested@2", false)]
    [InlineData("Requested@0 Active@1 Left@2 Requested@3", false)]
    [InlineData("Requested@0 Left@1 Requested@2 Rejected@3 Requested@4", false)]

    // They had not asked.
    [InlineData("Invited@0 Left@1 Requested@2", false)]

    // They are not asking now.
    [InlineData("Requested@0 Left@1 Requested@2 Left@3", false)]
    [InlineData("Requested@0 Left@1 Requested@2 Active@3", false)]
    public void Somebody_asks_again_when_they_took_their_last_request_back_within_a_day(
        string steps, bool isAskingAgain)
    {
        var path = steps.Split(' ')
            .Select(step => step.Split('@'))
            .Select(step => (
                Status: Enum.Parse<MembershipStatus>(step[0]),
                At: Now.AddHours(int.Parse(step[1], CultureInfo.InvariantCulture))))
            .ToList();

        var membership = Opened(path[0].Status);

        foreach (var (status, at) in path.Skip(1))
        {
            membership.MoveTo(status, Guid.NewGuid(), at).IsSuccess.Should().BeTrue();
        }

        membership.AsksAgainWithin(TimeSpan.FromDays(1)).Should().Be(isAskingAgain);
    }

    private static OrganizationMembership Opened(MembershipStatus status, string? message = null) =>
        OrganizationMembership.Open(
            OrganizationMembershipId.New(),
            OrganizationId.New(),
            UserId.New(),
            status,
            MembershipRole.Member,
            Guid.NewGuid(),
            Now,
            message).Value;
}
