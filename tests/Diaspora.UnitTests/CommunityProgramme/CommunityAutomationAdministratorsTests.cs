using Diaspora.Contracts.Automation.V1.Extensibility;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Modules.CommunityProgramme.Extensibility.Automation;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// Who hears that one of a community's automations has stopped — 22 Dec 2026. Only people who could turn
/// it back on, and in an archived community nobody can.
/// </summary>
public sealed class CommunityAutomationAdministratorsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);

    private readonly UserId _owner = UserId.New();
    private readonly UserId _administrator = UserId.New();

    [Fact]
    public async Task An_open_communitys_owner_and_administrators_are_told()
    {
        var community = Open();

        (await ToldAsync(community, Owner(community), Administrator(community)))
            .Should().Equal(_owner, _administrator);
    }

    [Fact]
    public async Task In_an_archived_community_nobody_is()
    {
        var community = Open();
        CommunityMembership[] running = [Owner(community), Administrator(community)];

        community.Archive("Wound up.").IsSuccess.Should().BeTrue();

        (await ToldAsync(community, running)).Should().BeEmpty("nobody there can turn anything on");
    }

    private static Task<IReadOnlyList<UserId>> ToldAsync(
        CommunityAggregate community, params CommunityMembership[] running)
    {
        var communities = Substitute.For<ICommunityRepository>();
        communities.GetAsync(community.Id, Arg.Any<CancellationToken>()).Returns(community);

        var memberships = Substitute.For<ICommunityMembershipRepository>();
        memberships.ListAdministratorsAsync(community.Id, Arg.Any<CancellationToken>()).Returns(running);

        return new CommunityAutomationAuthority(communities, memberships)
            .ListAdministratorsAsync(AutomationOwnerKind.Community, community.Id.Value);
    }

    private CommunityMembership Owner(CommunityAggregate community) =>
        CommunityMembership.Found(CommunityMembershipId.New(), community, _owner, Now).Value;

    private CommunityMembership Administrator(CommunityAggregate community)
    {
        var membership = CommunityMembership.Start(
            CommunityMembershipId.New(), community.Id, _administrator, CommunityMembershipState.Following).Value;

        membership.Join(community, requiresApproval: false, Now).IsSuccess.Should().BeTrue();
        membership.SetVisibility(CommunityMembershipVisibility.CommunityOnly);
        membership.Grant(CommunityMembershipRole.Administrator).IsSuccess.Should().BeTrue();

        return membership;
    }

    private static CommunityAggregate Open()
    {
        var community = CommunityAggregate.Propose(
            CommunityId.New(),
            CommunitySlug.FromName("Ewe Association").Value,
            "Ewe Association",
            CommunityType.NationalDiaspora,
            CommunityVisibility.Public,
            "GH").Value;

        community.Open().IsSuccess.Should().BeTrue();

        return community;
    }
}
