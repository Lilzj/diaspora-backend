using Diaspora.Modules.CommunityLife.Application.Privacy;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.CommunityLife.Infrastructure.Integration;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// The organizations a member must hand over before their account can be deleted — 21 Dec 2026. One
/// the member owns, with other members in it, needs a new owner or to be archived; one with a second
/// owner carries on without them.
/// </summary>
public sealed class OrganizationOwnershipBlockersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly UserId _member = UserId.New();
    private readonly List<OrganizationMembership> _memberships = [];
    private readonly Dictionary<OrganizationId, Organization> _organizations = [];
    private readonly Dictionary<OrganizationId, int> _owners = [];
    private readonly Dictionary<OrganizationId, int> _active = [];

    [Fact]
    public async Task Owning_an_organization_other_members_belong_to_refuses_the_deletion_and_names_both_ways_out()
    {
        var organization = Owned(activeMembers: 4);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("CommunityLife");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.OwnsOrganizationWithMembers);
        blocker.SubjectId.Should().Be(organization.Id.Value);
        blocker.SubjectName.Should().Be("Yaba Nigerian Association");
        blocker.Description.Should().Contain("Another member has to take it over first, or you can archive it");
    }

    [Fact]
    public async Task An_organization_with_nobody_else_in_it_refuses_nothing()
    {
        Owned(activeMembers: 1);

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_second_owner_carries_the_organization_on()
    {
        var organization = Owned(activeMembers: 4);
        _owners[organization.Id] = 2;

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_archived_organization_refuses_nothing()
    {
        var organization = Owned(activeMembers: 4);
        organization.Archive(Now, _member, "Wound up.").IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_administrator_who_does_not_own_the_organization_refuses_nothing()
    {
        Owned(activeMembers: 4, role: MembershipRole.Administrator);

        (await FindAsync()).Should().BeEmpty();
    }

    /// <summary>
    /// What CommunityProgramme is told, for its own refusal about programme members: the organizations
    /// this member alone owns that are still running, named, whether or not anybody else belongs.
    /// </summary>
    [Fact]
    public async Task The_directory_names_only_the_organizations_the_member_alone_runs()
    {
        var mine = Owned(activeMembers: 1);

        var carriedOn = Owned(activeMembers: 4);
        _owners[carriedOn.Id] = 2;

        var wound = Owned(activeMembers: 4);
        wound.Archive(Now, _member, "Wound up.").IsSuccess.Should().BeTrue();

        Owned(activeMembers: 4, role: MembershipRole.Administrator);

        var (memberships, organizations) = Repositories();
        var owned = await new OrganizationDirectory(organizations, memberships, Substitute.For<IOrganizationMembershipAudience>()).FindSolelyOwnedAsync(_member.Value);

        owned.Should().ContainSingle();
        owned[mine.Id.Value].Should().Be("Yaba Nigerian Association");
    }

    [Fact]
    public async Task The_directory_answers_nothing_for_no_member()
    {
        Owned(activeMembers: 4);

        var (memberships, organizations) = Repositories();

        (await new OrganizationDirectory(organizations, memberships, Substitute.For<IOrganizationMembershipAudience>()).FindSolelyOwnedAsync(Guid.Empty))
            .Should().BeEmpty();
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync()
    {
        var (memberships, organizations) = Repositories();

        return new OrganizationOwnershipBlockers(memberships, organizations).FindAsync(_member.Value);
    }

    private (IOrganizationMembershipRepository Memberships, IOrganizationRepository Organizations) Repositories()
    {
        var memberships = Substitute.For<IOrganizationMembershipRepository>();
        memberships.FindCurrentForMemberAsync(_member, Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(_memberships.ToList());
        memberships.CountByRoleAsync(default!, MembershipRole.Owner, default).ReturnsForAnyArgs(call =>
            Task.FromResult(_owners.GetValueOrDefault(call.ArgAt<OrganizationId>(0), 1)));
        memberships.CountByStatusAsync(default!, default).ReturnsForAnyArgs(call =>
            Task.FromResult<IReadOnlyDictionary<MembershipStatus, int>>(new Dictionary<MembershipStatus, int>
            {
                [MembershipStatus.Active] = _active.GetValueOrDefault(call.ArgAt<OrganizationId>(0)),
                [MembershipStatus.Invited] = 3
            }));

        var organizations = Substitute.For<IOrganizationRepository>();
        organizations.GetAsync(default!, default).ReturnsForAnyArgs(call =>
            Task.FromResult(_organizations.GetValueOrDefault(call.ArgAt<OrganizationId>(0))));

        return (memberships, organizations);
    }

    private Organization Owned(int activeMembers, MembershipRole role = MembershipRole.Owner)
    {
        var organization = Organization.Draft(
            OrganizationId.From(Guid.NewGuid()),
            _member,
            OrganizationName.Create("Yaba Nigerian Association").Value,
            CommunityLifeSlug.Create("yaba-nigerian-association").Value,
            CommunityLifeDescription.Create("A community body.").Value,
            "place-of-worship",
            CommunityLifeLocationContext.Create("NG", null, "Lagos").Value,
            Now).Value;

        _organizations[organization.Id] = organization;
        _active[organization.Id] = activeMembers;

        _memberships.Add(OrganizationMembership.Open(
            OrganizationMembershipId.From(Guid.NewGuid()),
            organization.Id,
            _member,
            MembershipStatus.Active,
            role,
            Guid.NewGuid(),
            Now).Value);

        return organization;
    }
}
