using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityProgramme.Application.Privacy;

/// <summary>
/// The groups a member must hand over before their account can be deleted (owner's decision,
/// 21 Dec 2026): a community they own that other members belong to, and a membership programme with
/// members in it, run by an organization they own.
/// <para>
/// <b>Handing over, not closing, is what the member is told to do.</b> A community's closure waits
/// thirty days for a Diaspora administrator, and an owner cannot simply leave
/// (<c>CommunityMembership.Leave</c> refuses them), so the way out is the ownership transfer: an offer
/// to one of the community's moderators or administrators. An archived community has nobody left to
/// hand it to and refuses nothing.
/// </para>
/// <para>
/// <b>Programme members count as the organization's members.</b> The organization's own blocker,
/// in CommunityLife, cannot see them: this module holds the programme and CommunityLife knows nothing
/// of it. Which organizations are the member's alone is CommunityLife's answer, though, since it
/// holds the owners: an organization may have a second owner, who carries it on, and an archived one
/// has nothing left to run. The first version assumed one owner and refused a member who had done
/// what the refusal asked.
/// </para>
/// </summary>
public sealed class CommunityOwnershipBlockers : IAccountDeletionBlockerProvider
{
    private readonly ICommunityMembershipRepository _memberships;
    private readonly ICommunityRepository _communities;
    private readonly IOrganizationDirectory _organizations;
    private readonly IProgrammeMembershipReports _programmes;

    public CommunityOwnershipBlockers(
        ICommunityMembershipRepository memberships,
        ICommunityRepository communities,
        IOrganizationDirectory organizations,
        IProgrammeMembershipReports programmes)
    {
        _memberships = memberships;
        _communities = communities;
        _organizations = organizations;
        _programmes = programmes;
    }

    public string Module => CommunityProgrammeModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var blockers = new List<AccountDeletionBlocker>();

        await AddCommunitiesAsync(userId, blockers, cancellationToken);
        await AddProgrammesAsync(userId, blockers, cancellationToken);

        return blockers;
    }

    private async Task AddCommunitiesAsync(
        Guid userId, List<AccountDeletionBlocker> blockers, CancellationToken cancellationToken)
    {
        var memberships = await _memberships.FindForMemberAsync(
            UserId.From(userId), communityIds: null, cancellationToken);

        foreach (var membership in memberships.Values)
        {
            if (!membership.IsCurrentMember || !membership.Holds(CommunityMembershipRole.Owner))
            {
                continue;
            }

            var community = await _communities.GetAsync(membership.CommunityId, cancellationToken);
            if (community is null || community.Status == CommunityStatus.Archived)
            {
                continue;
            }

            // Two are enough to know: the owner, and anybody else.
            var current = await _memberships.ListCurrentMemberIdsAsync(
                community.Id, skip: 0, take: 2, cancellationToken);

            if (current.All(member => member == userId))
            {
                continue;
            }

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.OwnsCommunityWithMembers,
                $"You own {community.Name}, and other members belong to it. Hand it over to one of its moderators or administrators first.",
                community.Id.Value,
                community.Name));
        }
    }

    private async Task AddProgrammesAsync(
        Guid userId, List<AccountDeletionBlocker> blockers, CancellationToken cancellationToken)
    {
        // One read across the boundary, names included.
        var owned = await _organizations.FindSolelyOwnedAsync(userId, cancellationToken);

        foreach (var (organizationId, name) in owned)
        {
            var counts = await _programmes.CountByStatusAsync(organizationId, cancellationToken);

            // Renewal due still grants the benefits, so it is still a member in the programme.
            var members =
                counts.GetValueOrDefault(ProgrammeMembershipStatus.Active)
                + counts.GetValueOrDefault(ProgrammeMembershipStatus.RenewalDue);

            if (members == 0)
            {
                continue;
            }

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.ProgrammeHasMembers,
                $"{name}, which you own, has members in its membership programme. Make another member an owner, or archive it, first.",
                organizationId,
                name));
        }
    }
}
