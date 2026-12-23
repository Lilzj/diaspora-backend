using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Persistence.Repositories;

/// <summary>
/// What goes with an account that is waiting to be deleted, and so is out of public sight until then
/// (23 Dec 2026): the events and series its owner runs for nobody else, and an organization with nobody else in
/// it. Written once, for the lists, the numbers, the map and everything by its link.
/// <para>
/// What a member runs for an organization that others belong to stays, because the organization does. With nobody
/// waiting every query here is returned as it came.
/// </para>
/// </summary>
internal static class LeavingOrganizers
{
    /// <summary>
    /// The organizations that close: somebody who is leaving owns them, and nobody who stays belongs to them.
    /// </summary>
    public static IQueryable<OrganizationId> ClosingWith(
        this IQueryable<OrganizationMembership> memberships, IReadOnlyList<UserId> leaving) =>
        memberships
            .Where(owner => owner.Status == MembershipStatus.Active
                && owner.Role == MembershipRole.Owner
                && leaving.Contains(owner.MemberUserId)
                && !memberships.Any(other => other.OrganizationId == owner.OrganizationId
                    && other.Status == MembershipStatus.Active
                    && !leaving.Contains(other.MemberUserId)))
            .Select(owner => owner.OrganizationId);

    public static IQueryable<CommunityEvent> WithoutLeaving(
        this IQueryable<CommunityEvent> events,
        IQueryable<OrganizationMembership> memberships,
        IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return events;
        }

        var closing = memberships.ClosingWith(leaving);

        return events.Where(communityEvent =>
            !leaving.Contains(communityEvent.OrganizerUserId)
            || (communityEvent.OrganizationId != null && !closing.Contains(communityEvent.OrganizationId)));
    }

    public static IQueryable<EventSeries> WithoutLeaving(
        this IQueryable<EventSeries> series,
        IQueryable<OrganizationMembership> memberships,
        IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return series;
        }

        var closing = memberships.ClosingWith(leaving);

        return series.Where(row =>
            !leaving.Contains(row.OrganizerUserId)
            || (row.OrganizationId != null && !closing.Contains(row.OrganizationId)));
    }

    public static IQueryable<Organization> WithoutLeaving(
        this IQueryable<Organization> organizations,
        IQueryable<OrganizationMembership> memberships,
        IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return organizations;
        }

        var closing = memberships.ClosingWith(leaving);

        return organizations.Where(organization => !closing.Contains(organization.Id));
    }
}
