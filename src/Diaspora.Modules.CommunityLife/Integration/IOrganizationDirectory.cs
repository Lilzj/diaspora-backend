namespace Diaspora.Modules.CommunityLife.Integration;

/// <summary>
/// The read surface other modules use to look organizations up.
/// <para>
/// <b>This is the contract that stops the next vertical growing its own organization model.</b> B7
/// made the same promise for providers and B11 for neighbourhoods; this keeps it for the bodies
/// members actually belong to. A guide written by an association, a job posted through a student
/// society, a marketplace stall run by a church — each stores an organization identifier and asks
/// here, rather than growing an organization table of its own.
/// </para>
/// <para>
/// Deliberately narrower than <c>IOrganizationRepository</c>. A consumer needs to resolve an
/// organization, render a card and check a badge; it does not need to publish one, suspend one or
/// rewrite its opening hours, and handing it the repository would give it all three. Only
/// discoverable organizations resolve — a consumer holding the identifier of a draft gets null,
/// exactly as it would for one that never existed.
/// </para>
/// <para>
/// <b>Every method degrades rather than throws.</b> A consumer holding a stale identifier is an
/// ordinary state, not an exceptional one.
/// </para>
/// </summary>
public interface IOrganizationDirectory
{
    /// <summary>One organization, or null when it does not exist or is not discoverable.</summary>
    Task<OrganizationSummary?> FindAsync(
        Guid organizationId, CancellationToken cancellationToken = default);

    /// <summary>One organization by its deep-link handle.</summary>
    Task<OrganizationSummary?> FindBySlugAsync(
        string slug, CancellationToken cancellationToken = default);

    /// <summary>
    /// Several at once. The N+1 guard for any screen rendering a list of things that each name an
    /// organization. Absent and undiscoverable organizations are simply missing from the answer.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, OrganizationSummary>> FindManyAsync(
        IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a member may act on behalf of an organization at a given level of authority.
    /// <para>
    /// The one authorisation question a consuming vertical asks: may this person post a guide as
    /// this association, list a stall as this church. Asking here rather than reimplementing role
    /// comparison is what stops five modules disagreeing about what an administrator may do.
    /// </para>
    /// <para>
    /// <paramref name="minimumRole"/> is the role's name — <c>Member</c>, <c>Volunteer</c>,
    /// <c>Moderator</c>, <c>Organizer</c>, <c>Administrator</c>, <c>Owner</c>. A string rather than
    /// the enum, so a consumer references nothing of this module's; an unrecognised name is treated
    /// as the highest role, which fails closed.
    /// </para>
    /// </summary>
    Task<bool> CanActOnBehalfAsync(
        Guid organizationId,
        Guid userId,
        string minimumRole,
        CancellationToken cancellationToken = default);

    /// <summary>Organizations the member currently belongs to. Bounded, for a picker.</summary>
    Task<IReadOnlyList<OrganizationSummary>> FindForMemberAsync(
        Guid userId, int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// The member's current standing in one organization, or null when they have none.
    /// <para>
    /// <b>The read behind <see cref="CanActOnBehalfAsync"/>, for a consumer that has to render the
    /// answer rather than compare against it.</b> B18 projects the role into a capability set the
    /// client draws a dashboard from; asking the boolean question ten times would be ten round trips
    /// and would still not tell the screen which role to display.
    /// </para>
    /// <para>
    /// Current memberships only, which is what makes it safe: an ended membership resolves to null
    /// here exactly as it denies there, so the two cannot disagree.
    /// </para>
    /// </summary>
    Task<OrganizationMembershipSummary?> FindMembershipAsync(
        Guid organizationId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every current membership the member holds, with its role. Bounded, for a picker.
    /// <para>
    /// The companion to <see cref="FindForMemberAsync"/>, which answers the same question without
    /// the role. Both are kept: a consumer rendering organization cards wants the summaries, and one
    /// rendering an administrator's picker wants the roles.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<OrganizationMembershipSummary>> FindMembershipsForMemberAsync(
        Guid userId, int limit = 20, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everybody who runs an organization, longest-standing first: its administrators and owners (1 Jan 2027).
    /// <para>
    /// For whoever has to tell them something. Who they are is on the organization's own pages, for those who may see it,
    /// so a consumer does not pass this on.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Guid>> FindPeopleWhoRunAsync(
        Guid organizationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The organizations this member alone owns that are not archived, by identifier, with their
    /// names (21 Dec 2026).
    /// <para>
    /// <b>The question an account deletion asks</b>: which bodies would be left with nobody to run
    /// them. An organization may have more than one owner, since an owner names another before
    /// stepping down, and one with a second owner carries on without this member; an archived one has
    /// nothing left to run. Drafts are included and named, unlike everywhere else on this directory,
    /// because they are the member's own and only the member is shown the answer.
    /// </para>
    /// </summary>
    Task<IReadOnlyDictionary<Guid, string>> FindSolelyOwnedAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The organizations nobody is left to run once this member has gone (22 Dec 2026): among
    /// <paramref name="organizationIds"/> and those the member owns or created, each with no other owner
    /// and nobody else in it, or already closed.
    /// <para>
    /// <b>The question another module's erasure asks, and the same answer before and after this module's
    /// own.</b> That runs first and ends the member's memberships, after which
    /// <see cref="FindSolelyOwnedAsync"/> finds nothing. This asks who else there is instead, and reaches
    /// the member's own organizations by who created them, which an erasure keeps. An identifier that
    /// names no organization is not answered: nothing is known about it.
    /// </para>
    /// </summary>
    Task<IReadOnlySet<Guid>> FindLeftWithNobodyAsync(
        Guid userId,
        IReadOnlyCollection<Guid> organizationIds,
        CancellationToken cancellationToken = default);
}
