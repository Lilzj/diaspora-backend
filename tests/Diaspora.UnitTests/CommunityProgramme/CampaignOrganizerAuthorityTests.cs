using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Application.Financial;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// Whose fundraisers would be left with nobody to run them (23 Dec 2026): what decides whether the money in an
/// organisation's fundraiser holds an account deletion up.
/// </summary>
public sealed class CampaignOrganizerAuthorityTests
{
    private readonly Guid _member = Guid.NewGuid();

    [Fact]
    public async Task It_names_what_the_member_runs_and_nobody_else_would()
    {
        var (alone, shared, joined, left) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var organizations = Substitute.For<IOrganizationDirectory>();
        organizations.FindMembershipsForMemberAsync(_member, Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(
        [
            In(alone, "Owner"),
            In(shared, "Administrator"),
            In(joined, "Member")
        ]);

        // The directory answers for what the member once created as well, whether they are still in it or not.
        organizations
            .FindLeftWithNobodyAsync(_member, Arg.Any<IReadOnlyCollection<Guid>>(), Arg.Any<CancellationToken>())
            .Returns(new HashSet<Guid> { alone, joined, left });

        var found = await new CampaignOrganizerAuthority(
                new CommunityProgrammeAccessService(new FakeCurrentUser(), organizations), organizations)
            .FindRunByNobodyElseAsync(_member);

        found.Should().BeEquivalentTo(
            [alone], "others run the second, and in the other two they could not settle anything themselves");
    }

    private OrganizationMembershipSummary In(Guid organization, string role) => new()
    {
        MembershipId = Guid.NewGuid(),
        OrganizationId = organization,
        MemberUserId = _member,
        Role = role,
        Status = "Active",
        JoinedAt = DateTimeOffset.UnixEpoch
    };
}
