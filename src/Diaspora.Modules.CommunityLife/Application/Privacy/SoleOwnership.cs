using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Application.Privacy;

/// <summary>
/// The organizations a member alone owns that are still running (21 Dec 2026): the ones nobody could
/// run if the member's account were deleted.
/// <para>
/// <b>One answer for both refusals that need it.</b> This module refuses a deletion for such an
/// organization with other members in it, and CommunityProgramme for one whose membership programme
/// has members, through <see cref="Integration.IOrganizationDirectory.FindSolelyOwnedAsync"/>. The
/// programme's first version assumed an organization has exactly one owner, but an owner may name a
/// second before stepping down: a member who did what the refusal told them to was still refused, and
/// so was one who archived the organization, which this module's refusal offers as the other way out.
/// </para>
/// <para>
/// A second owner carries the organization on, and an archived one has nothing left to run, so
/// neither is returned. A draft is: it is the member's, and nobody else could finish it.
/// </para>
/// </summary>
public static class SoleOwnership
{
    public static async Task<IReadOnlyList<Organization>> FindAsync(
        IOrganizationMembershipRepository memberships,
        IOrganizationRepository organizations,
        UserId userId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memberships);
        ArgumentNullException.ThrowIfNull(organizations);
        ArgumentNullException.ThrowIfNull(userId);

        var owned = new List<Organization>();

        // Highest role first, so every organization the member owns is in the first page.
        var current = await memberships.FindCurrentForMemberAsync(
            userId, CommunityLifeLimits.MaxPageSize, cancellationToken);

        foreach (var membership in current)
        {
            if (membership.Role != MembershipRole.Owner)
            {
                continue;
            }

            if (await memberships.CountByRoleAsync(membership.OrganizationId, MembershipRole.Owner, cancellationToken) > 1)
            {
                continue;
            }

            var organization = await organizations.GetAsync(membership.OrganizationId, cancellationToken);
            if (organization is null || organization.Status == OrganizationStatus.Archived)
            {
                continue;
            }

            owned.Add(organization);
        }

        return owned;
    }
}
