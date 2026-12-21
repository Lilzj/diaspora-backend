using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Application.Privacy;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// The communities and programmes a member must hand over before their account can be deleted —
/// 21 Dec 2026. A community with other members needs somebody to run it; one with nobody else in it,
/// or one already archived, does not.
/// </summary>
public sealed class CommunityOwnershipBlockersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly UserId _member = UserId.New();
    private readonly Dictionary<CommunityId, CommunityMembership> _memberships = [];
    private readonly Dictionary<CommunityId, CommunityAggregate> _communities = [];
    private readonly Dictionary<CommunityId, List<Guid>> _current = [];
    private readonly Dictionary<Guid, string> _solelyOwned = [];
    private readonly Dictionary<Guid, IReadOnlyDictionary<ProgrammeMembershipStatus, int>> _programmes = [];
    private IProgrammeMembershipReports _programmeReports = Substitute.For<IProgrammeMembershipReports>();

    [Fact]
    public async Task Owning_a_community_other_members_belong_to_refuses_the_deletion()
    {
        var community = Owned("Nigerians in Leeds", others: 1);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("CommunityProgramme");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.OwnsCommunityWithMembers);
        blocker.SubjectId.Should().Be(community.Id.Value);
        blocker.SubjectName.Should().Be("Nigerians in Leeds");
        blocker.Description.Should().Contain("Hand it over to one of its moderators or administrators");
    }

    [Fact]
    public async Task A_community_with_nobody_else_in_it_refuses_nothing()
    {
        Owned("Just me", others: 0);

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_archived_community_refuses_nothing()
    {
        var community = Owned("Closed for good", others: 3);
        community.Archive("Wound up.").IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Belonging_to_a_community_without_owning_it_refuses_nothing()
    {
        var community = Open("Somebody else's");
        var joined = CommunityMembership.Start(
            CommunityMembershipId.New(), community.Id, _member, CommunityMembershipState.Interested).Value;
        joined.Join(community, requiresApproval: false, Now).IsSuccess.Should().BeTrue();
        joined.IsCurrentMember.Should().BeTrue();

        _memberships[community.Id] = joined;
        _current[community.Id] = [_member.Value, Guid.NewGuid()];

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_organization_the_member_owns_with_people_in_its_programme_refuses_the_deletion()
    {
        var organization = OwnedOrganization(active: 2, renewalDue: 1);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Kind.Should().Be(AccountDeletionBlockerKind.ProgrammeHasMembers);
        blocker.SubjectId.Should().Be(organization);
        blocker.SubjectName.Should().Be("Ewe Association");
        blocker.Description.Should().Contain("Make another member an owner, or archive it");
    }

    [Fact]
    public async Task A_programme_whose_members_have_all_lapsed_refuses_nothing()
    {
        OwnedOrganization(active: 0, renewalDue: 0, expired: 4);

        (await FindAsync()).Should().BeEmpty();
    }

    /// <summary>
    /// An organization with a second owner, an archived one, or one the member does not own at all is
    /// left out of CommunityLife's answer, and its programme is never asked about. The first version
    /// read the member's role here and assumed one owner, so a member who named a second owner, as
    /// the refusal told them to, was still refused.
    /// </summary>
    [Fact]
    public async Task Only_an_organization_the_member_alone_owns_is_asked_about()
    {
        var carriedOn = OwnedOrganization(active: 5, renewalDue: 0);
        _solelyOwned.Remove(carriedOn);

        (await FindAsync()).Should().BeEmpty("another owner carries the organization and its programme on");
        await _programmeReports.DidNotReceive().CountByStatusAsync(carriedOn, Arg.Any<CancellationToken>());
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync()
    {
        var memberships = Substitute.For<ICommunityMembershipRepository>();
        memberships.FindForMemberAsync(_member, null, Arg.Any<CancellationToken>())
            .Returns(_memberships.ToDictionary(pair => pair.Key, pair => pair.Value));
        memberships.ListCurrentMemberIdsAsync(default!, default, default, default).ReturnsForAnyArgs(call =>
            Task.FromResult<IReadOnlyList<Guid>>(
                [.. _current.GetValueOrDefault(call.ArgAt<CommunityId>(0), []).Take(call.ArgAt<int>(2))]));

        var communities = Substitute.For<ICommunityRepository>();
        communities.GetAsync(default!, default).ReturnsForAnyArgs(call =>
            Task.FromResult(_communities.GetValueOrDefault(call.ArgAt<CommunityId>(0))));

        var organizations = Substitute.For<IOrganizationDirectory>();
        organizations.FindSolelyOwnedAsync(_member.Value, Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>(_solelyOwned)));

        _programmeReports = Substitute.For<IProgrammeMembershipReports>();
        _programmeReports.CountByStatusAsync(default, default).ReturnsForAnyArgs(call =>
            Task.FromResult(_programmes.GetValueOrDefault(call.ArgAt<Guid>(0))
                ?? new Dictionary<ProgrammeMembershipStatus, int>()));

        return new CommunityOwnershipBlockers(memberships, communities, organizations, _programmeReports)
            .FindAsync(_member.Value);
    }

    private CommunityAggregate Owned(string name, int others)
    {
        var community = Open(name);
        _memberships[community.Id] = CommunityMembership.Found(CommunityMembershipId.New(), community, _member, Now).Value;
        _current[community.Id] = [_member.Value, .. Enumerable.Range(0, others).Select(_ => Guid.NewGuid())];
        return community;
    }

    private CommunityAggregate Open(string name)
    {
        var community = CommunityAggregate.Propose(
            CommunityId.From(Guid.NewGuid()),
            CommunitySlug.FromName(name).Value,
            name,
            CommunityType.NationalDiaspora,
            CommunityVisibility.Public,
            "NG").Value;

        community.Open().IsSuccess.Should().BeTrue();
        _communities[community.Id] = community;
        return community;
    }

    private Guid OwnedOrganization(int active, int renewalDue, int expired = 0)
    {
        var organization = Guid.NewGuid();

        _solelyOwned[organization] = "Ewe Association";

        _programmes[organization] = new Dictionary<ProgrammeMembershipStatus, int>
        {
            [ProgrammeMembershipStatus.Active] = active,
            [ProgrammeMembershipStatus.RenewalDue] = renewalDue,
            [ProgrammeMembershipStatus.Expired] = expired
        };

        return organization;
    }
}
