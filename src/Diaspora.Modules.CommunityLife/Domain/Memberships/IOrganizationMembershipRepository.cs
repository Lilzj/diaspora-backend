using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Pagination;

namespace Diaspora.Modules.CommunityLife.Domain.Memberships;

/// <summary>
/// How the module reads and writes memberships.
/// <para>
/// Every method that answers a question about one member in one organization takes both
/// identifiers, because that pair is the natural key and every authorisation check in the module
/// asks it. There is deliberately no "get all memberships" — a caller that wants to iterate every
/// membership on the platform is about to do something this module should be doing for it.
/// </para>
/// </summary>
public interface IOrganizationMembershipRepository
{
    Task<OrganizationMembership?> GetAsync(
        OrganizationMembershipId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The membership joining one member to one organization, whatever its status.
    /// <para>
    /// Returns ended memberships too, and that is load-bearing: somebody an administrator removed
    /// must not be able to rejoin by creating a second row, and the only way to know is to look at
    /// the one that already exists.
    /// </para>
    /// </summary>
    Task<OrganizationMembership?> FindAsync(
        OrganizationId organizationId,
        UserId memberUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The caller's current standing in an organization, or null when they have none.
    /// <para>
    /// The single most-called method in the module: every event write, every membership decision
    /// and every media change asks it. Current only — an ended membership grants nothing.
    /// </para>
    /// <para>
    /// <b>For reading only: what it returns is not tracked.</b> A change made to it is dropped, or
    /// refused as a concurrency conflict once it is passed to <see cref="Update"/>. To change a
    /// membership, load it with <see cref="FindAsync"/> or <see cref="GetAsync"/>.
    /// </para>
    /// </summary>
    Task<OrganizationMembership?> FindCurrentAsync(
        OrganizationId organizationId,
        UserId memberUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Every organization the member currently belongs to. Bounded, for a picker.</summary>
    Task<IReadOnlyList<OrganizationMembership>> FindCurrentForMemberAsync(
        UserId memberUserId, int limit = 50, CancellationToken cancellationToken = default);

    Task<CursorPagedResult<OrganizationMembership>> SearchAsync(
        MembershipQueryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>How many members an organization has in each of the given statuses.</summary>
    Task<IReadOnlyDictionary<MembershipStatus, int>> CountByStatusAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The member who owns an organization, or null when it has none.
    /// <para>
    /// Every organization is created with one. Null therefore means something is wrong rather than
    /// something ordinary, and callers should treat it as "nobody to reach" rather than
    /// substituting an administrator on their own authority.
    /// </para>
    /// <para>
    /// The one who has belonged longest, when there are two. There are once somebody who was invited
    /// as an owner has accepted, and it stays with the first until they stand down. Handing it on
    /// never makes two: both roles change in one save.
    /// </para>
    /// </summary>
    Task<OrganizationMembership?> FindOwnerAsync(
        OrganizationId organizationId,
        CancellationToken cancellationToken = default);

    /// <summary>How many members hold at least the given role. The last-owner check.</summary>
    Task<int> CountByRoleAsync(
        OrganizationId organizationId,
        MembershipRole role,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Which of these organizations close with an account that is waiting to be deleted (23 Dec 2026): somebody
    /// who is leaving owns them, and nobody who stays belongs to them. Until then they are out of public sight.
    /// </summary>
    Task<IReadOnlySet<OrganizationId>> FindClosingAsync(
        IReadOnlyCollection<OrganizationId> organizationIds, CancellationToken cancellationToken = default);

    /// <summary>Memberships whose renewal window has passed. The lapse sweep's work list.</summary>
    Task<IReadOnlyList<OrganizationMembership>> FindLapsedAsync(
        DateTimeOffset asOf, int batchSize, CancellationToken cancellationToken = default);

    Task AddAsync(
        OrganizationMembership membership, CancellationToken cancellationToken = default);

    void Update(OrganizationMembership membership);
}

/// <summary>
/// Who to reach in an organization: its members a page at a time, and the people who run it. What an
/// automation asks, and nothing that decides about one member's standing.
/// </summary>
public interface IOrganizationMembershipAudience
{
    /// <summary>
    /// One page of an organization's current members, oldest first — B23.x Wave 12.
    /// <para>
    /// <b>Ascending by when they joined, because the past does not change.</b> A descending or
    /// relevance-ordered walk shifts under a member joining mid-page, so somebody is skipped and
    /// somebody is visited twice. That is tolerable in a directory a person is scrolling and is not
    /// tolerable for the caller this grew for — an automation notifying an organization's members —
    /// where the two symptoms are a member who was not told and a member told twice.
    /// </para>
    /// <para>
    /// Offset paging rather than the cursor <see cref="IOrganizationMembershipRepository.SearchAsync"/>
    /// uses, because the caller is a bounded server-side walk under a ceiling rather than a client
    /// scrolling a list, and it holds no state between pages. Returns identifiers only: a broadcast
    /// needs nothing else about a membership, and returning the aggregate would put a member's request
    /// message and their admission decision inside an automation's working set.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Guid>> ListCurrentMemberPageAsync(
        OrganizationId organizationId,
        int skip,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The current members holding at least the given role, longest-standing first: the people
    /// <see cref="IOrganizationMembershipRepository.CountByRoleAsync"/> counts. For a role that is
    /// appointed, never for <see cref="MembershipRole.Member"/>, which is everybody and is what
    /// <see cref="ListCurrentMemberPageAsync"/> pages through.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListByRoleAsync(
        OrganizationId organizationId,
        MembershipRole role,
        CancellationToken cancellationToken = default);
}
