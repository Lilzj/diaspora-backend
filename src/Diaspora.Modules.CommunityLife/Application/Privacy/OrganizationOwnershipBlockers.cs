using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Application.Privacy;

/// <summary>
/// The organizations a member must hand over before their account can be deleted (owner's decision,
/// 21 Dec 2026): one they own that other members belong to.
/// <para>
/// <b>Two ways out, and the member is told both.</b> Another member can take it over, which is how the
/// organization carries on; or the organization can be archived, which its owners may do and
/// which leaves nothing for anybody to run. An archived organization refuses nothing, and neither does
/// one with a second owner, who carries on without this member. A membership programme's members also
/// count, and the CommunityProgramme module, which holds the programme, asks about them. Both ask
/// <see cref="SoleOwnership"/> which organizations are the member's alone, so the two cannot disagree.
/// </para>
/// </summary>
public sealed class OrganizationOwnershipBlockers : IAccountDeletionBlockerProvider
{
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IOrganizationRepository _organizations;

    public OrganizationOwnershipBlockers(
        IOrganizationMembershipRepository memberships, IOrganizationRepository organizations)
    {
        _memberships = memberships;
        _organizations = organizations;
    }

    public string Module => CommunityLifeModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var blockers = new List<AccountDeletionBlocker>();

        var owned = await SoleOwnership.FindAsync(_memberships, _organizations, UserId.From(userId), cancellationToken);

        foreach (var organization in owned)
        {
            var counts = await _memberships.CountByStatusAsync(organization.Id, cancellationToken);
            if (counts.GetValueOrDefault(MembershipStatus.Active) <= 1)
            {
                continue;
            }

            var name = organization.Name.Value;

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.OwnsOrganizationWithMembers,
                $"You own {name}, and other members belong to it. Another member has to take it over first, or you can archive it.",
                organization.Id.Value,
                name));
        }

        return blockers;
    }
}
