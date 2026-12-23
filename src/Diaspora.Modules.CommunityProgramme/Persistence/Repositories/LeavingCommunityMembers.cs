using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.SharedKernel.Identity;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.Modules.CommunityProgramme.Persistence.Repositories;

/// <summary>
/// What a community stops showing of a member who waits for their account to be deleted (23 Dec 2026): their line
/// on its lists, and itself in the directory when nobody else belongs to it. With nobody waiting every query here
/// is returned as it came.
/// </summary>
internal static class LeavingCommunityMembers
{
    public static IQueryable<CommunityMembership> WithoutLeaving(
        this IQueryable<CommunityMembership> memberships, IReadOnlyList<UserId> leaving) =>
        leaving.Count == 0
            ? memberships
            : memberships.Where(membership => !leaving.Contains(membership.MemberId));

    /// <summary>
    /// Not those the erasure will archive: owned by somebody who is leaving, with no other current member. The
    /// states are spelled out, because <c>IsCurrentMember</c> does not translate.
    /// </summary>
    public static IQueryable<CommunityAggregate> WithoutLeaving(
        this IQueryable<CommunityAggregate> communities,
        IQueryable<CommunityMembership> memberships,
        IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return communities;
        }

        var current = memberships.Where(membership =>
            membership.State == CommunityMembershipState.Member
            || membership.State == CommunityMembershipState.VerifiedMember);

        return communities.Where(community =>
            !current.Any(owner => owner.CommunityId == community.Id
                && owner.Roles.Contains("Owner")
                && leaving.Contains(owner.MemberId))
            || current.Any(other => other.CommunityId == community.Id && !leaving.Contains(other.MemberId)));
    }
}
