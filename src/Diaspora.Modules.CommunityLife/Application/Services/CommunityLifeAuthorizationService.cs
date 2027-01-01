using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Answers the second authorisation question: may this caller do this <em>here</em>?
/// <para>
/// <b>The permission catalogue answers the first — "may this person publish events at all" — and it
/// cannot answer this one.</b> Whether the caller may publish under <em>this</em> organization is a
/// fact about a membership row, and no token can carry it. Every write handler in the module comes
/// through here.
/// </para>
/// <para>
/// <b>The membership role is the module's real authorisation model.</b> A volunteer may work a door
/// and nothing else; an organizer may run events; an administrator may manage the page and its
/// members; an owner may hand the organization on. Each is a comparison against a minimum, which is
/// why <c>MembershipRole</c> is ordered and why its numbering leaves gaps.
/// </para>
/// <para>
/// <b>Staff never pass a write check.</b> A moderator or an administrator does not edit, publish,
/// reschedule, cancel, archive or delete anybody's event, series or organization, check people in,
/// or admit, invite, promote or remove its members through the owner's routes: there are no support
/// edits on a member's behalf. Staff act on somebody else's subject only through the moderation
/// surface — <c>/moderation</c>, <c>/reports</c> and <c>/featured</c> — which asks
/// <see cref="RequireStaff"/> and never comes through the write checks below. A member of staff who
/// genuinely belongs to an organization is what they are there: a member with a role, no more.
/// </para>
/// <para>
/// <b>What staff keep is sight.</b> The read checks still let staff see a hidden, private or
/// unpublished subject, because a moderator who cannot see what was reported cannot review it; and
/// the management-read checks let them read what an organizer reads about it. Those are reads
/// only, and no write handler may use them.
/// </para>
/// <para>
/// <b>There is deliberately no staff bypass on an attendee list.</b> Reading who is coming to a
/// named event — an immigration advice session, a support meeting, a political association's AGM —
/// is a different act from moderating a public page, and it should require a deliberate support tool
/// rather than fall out of a role check in a general-purpose helper. B9, B10 and B11 draw the same
/// line; here it protects who a member associates with.
/// </para>
/// </summary>
public sealed class CommunityLifeAuthorizationService
{
    private static readonly HashSet<string> StaffRoles =
        new(StringComparer.OrdinalIgnoreCase) { "Moderator", "Admin", "SuperAdmin" };

    private readonly ICurrentUser _currentUser;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IEventRsvpRepository _rsvps;
    private readonly ILeavingMembers _leaving;

    public CommunityLifeAuthorizationService(
        ICurrentUser currentUser,
        IOrganizationMembershipRepository memberships,
        IEventRsvpRepository rsvps,
        ILeavingMembers leaving)
    {
        _currentUser = currentUser;
        _memberships = memberships;
        _rsvps = rsvps;
        _leaving = leaving;
    }

    /// <summary>The caller, or null when the request is anonymous.</summary>
    public UserId? CallerId => _currentUser.UserId;

    public bool IsAuthenticated => _currentUser.UserId is not null;

    /// <summary>
    /// Whether the caller holds a platform staff role. Decides what a caller may <em>see</em> and
    /// whether they may use the moderation surface; never whether a subject is theirs.
    /// </summary>
    public bool IsStaff => _currentUser.Role is { } role && StaffRoles.Contains(role);

    /// <summary>The caller, or a failure. The first line of every write handler.</summary>
    public Result<UserId> RequireCaller() =>
        _currentUser.UserId is { } userId
            ? Result.Success(userId)
            : Result.Failure<UserId>(CommunityLifeErrors.NotAuthenticated);

    // ════════════════════════════════════════════════════════════════════════════════════════
    // What goes with an account that is waiting to be deleted (23 Dec 2026)
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Whether nobody is left in an organization but somebody who is leaving. Nobody joins such a one either:
    /// they would bring its page back for everybody, and the account could not be deleted while they belong.
    /// </summary>
    public Task<bool> IsHiddenByLeavingAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        return IsHiddenByLeavingAsync(organization.Id, cancellationToken);
    }

    /// <inheritdoc cref="IsHiddenByLeavingAsync(Organization, CancellationToken)"/>
    public async Task<bool> IsHiddenByLeavingAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organizationId);

        return (await _memberships.FindClosingAsync([organizationId], cancellationToken)).Count > 0;
    }

    /// <summary>
    /// Whether an event is run by somebody who is leaving, for nobody else. What they run for an organization
    /// that others belong to stays, because the organization does.
    /// </summary>
    public Task<bool> IsHiddenByLeavingAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return IsHiddenByLeavingAsync(
            communityEvent.OrganizerUserId, communityEvent.OrganizationId, cancellationToken);
    }

    private async Task<bool> IsHiddenByLeavingAsync(
        UserId organizer, OrganizationId? organization, CancellationToken cancellationToken) =>
        await _leaving.IncludesAsync(organizer, cancellationToken)
        && (organization is null || await IsHiddenByLeavingAsync(organization, cancellationToken));

    // ════════════════════════════════════════════════════════════════════════════════════════
    // Organization scope
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The caller's current membership in an organization, or null.</summary>
    public async Task<OrganizationMembership?> FindMembershipAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return null;
        }

        return await _memberships.FindCurrentAsync(organizationId, userId, cancellationToken);
    }

    /// <summary>
    /// Whether the caller's own membership opens a private organization to them:
    /// <see cref="OrganizationMembership.OpensPrivateOrganization"/>. Staff, and a page that is not
    /// published, are for <see cref="RequireOrganizationManagementReadAsync"/>.
    /// </summary>
    public async Task<bool> OpensPrivateOrganizationAsync(
        OrganizationId organizationId, CancellationToken cancellationToken = default) =>
        _currentUser.UserId is { } userId
        && (await _memberships.FindAsync(organizationId, userId, cancellationToken))
            ?.OpensPrivateOrganization == true;

    /// <summary>
    /// Requires the caller to hold at least a given role in an organization.
    /// <para>
    /// Staff are held to the same rule as everybody else: their membership decides, and without one
    /// they are refused. The refusal is a forbidden that names the role rather than a not-found,
    /// because an organization page the caller can plainly see is not a secret and pretending
    /// otherwise would leave them unable to learn that joining is the answer.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireRoleAsync(
        OrganizationId organizationId,
        MembershipRole minimumRole,
        CancellationToken cancellationToken = default)
    {
        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        var membership = await _memberships.FindCurrentAsync(
            organizationId, caller.Value, cancellationToken);

        if (membership is null)
        {
            return Result.Failure<UserId>(CommunityLifeErrors.NotOrganizationMember);
        }

        return membership.HasAtLeast(minimumRole)
            ? caller
            : Result.Failure<UserId>(minimumRole switch
            {
                MembershipRole.Owner => CommunityLifeErrors.NotOrganizationOwner,
                MembershipRole.Administrator => CommunityLifeErrors.NotOrganizationAdministrator,
                _ => CommunityLifeErrors.InsufficientMembershipRole
            });
    }

    /// <summary>
    /// Whether the caller administers an organization. Every check that asks this asks it here.
    /// <para>
    /// <b>Their membership decides, whoever created the organization.</b> Who created it is written
    /// once and never changes, so letting the creator in on that alone left them running it after
    /// they had handed it on, been stood down, been removed or left.
    /// </para>
    /// <para>
    /// The creator is let in without a membership only while they have no record there at all. That
    /// means the owner's was never written, and without this nobody could edit the page or take it
    /// down. A membership that ends is kept rather than deleted, so a creator who has gone still has
    /// a record, and it says so.
    /// </para>
    /// <para>
    /// <paramref name="membership"/> is what <see cref="FindMembershipAsync"/> answered for the
    /// organization, passed in because most callers need it for something else as well.
    /// </para>
    /// </summary>
    public Task<bool> AdministersAsync(
        Organization organization,
        OrganizationMembership? membership,
        CancellationToken cancellationToken = default) =>
        AdministersAsync(organization, _currentUser.UserId, membership, cancellationToken);

    /// <summary>The same about any member, for a question that is not about whoever is asking.</summary>
    public async Task<bool> IsAdministeredByAsync(
        Organization organization, UserId member, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        return await AdministersAsync(
            organization,
            member,
            await _memberships.FindCurrentAsync(organization.Id, member, cancellationToken),
            cancellationToken);
    }

    private async Task<bool> AdministersAsync(
        Organization organization,
        UserId? member,
        OrganizationMembership? membership,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(organization);

        if (membership is not null)
        {
            return membership.HasAtLeast(MembershipRole.Administrator);
        }

        return member is not null
            && organization.CreatedByUserId == member
            && await _memberships.FindAsync(organization.Id, member, cancellationToken) is null;
    }

    /// <summary>
    /// Whether the caller may write to an organization page, which is to say administers it.
    /// </summary>
    public async Task<Result<UserId>> RequireOrganizationWriteAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        var membership = await FindMembershipAsync(organization.Id, cancellationToken);

        if (await AdministersAsync(organization, membership, cancellationToken))
        {
            return caller;
        }

        return Result.Failure<UserId>(
            membership is null
                ? CommunityLifeErrors.NotOrganizationMember
                : CommunityLifeErrors.NotOrganizationAdministrator);
    }

    /// <summary>
    /// Whether the caller may read what an organization's administrators read: a page that is not
    /// public, and its dashboard. Its administrators may, and so may staff reviewing it.
    /// <para>
    /// <b>A read, and only a read.</b> No write handler may use this; a write goes through
    /// <see cref="RequireOrganizationWriteAsync"/>, which staff never pass.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireOrganizationManagementReadAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        return IsStaff
            ? caller
            : await RequireOrganizationWriteAsync(organization, cancellationToken);
    }

    /// <summary>
    /// Whether the caller may see this page at all.
    /// <para>
    /// A published or active body is public. Anything else — a draft, an archived page, one a
    /// moderator has hidden — resolves only for somebody who could write to it, or for staff
    /// reviewing it: a moderator who cannot open a page they hid cannot decide whether to lift it.
    /// </para>
    /// <para>
    /// <b>A published body kept private also opens to the people in it, and to whoever it
    /// invited.</b> The invitation is answered on this page, and until 22 Dec 2026 the page told
    /// the person invited that the organization did not exist.
    /// </para>
    /// <para>
    /// One left with nobody but somebody waiting for their account to be deleted closes with it, so it is no
    /// longer public either.
    /// </para>
    /// </summary>
    public async Task<bool> CanReadOrganizationAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        if (organization is { Status: OrganizationStatus.Published or OrganizationStatus.Active }
            && organization.ModerationState is CommunityLifeModerationState.Clear
                or CommunityLifeModerationState.Flagged
            && (organization.Visibility != OrganizationVisibility.Private
                || await OpensPrivateOrganizationAsync(organization.Id, cancellationToken))
            && !await IsHiddenByLeavingAsync(organization, cancellationToken))
        {
            return true;
        }

        var manager = await RequireOrganizationManagementReadAsync(organization, cancellationToken);

        return manager.IsSuccess;
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // Event scope
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Whether the caller may write to an event.
    /// <para>
    /// The organizer always may. Where an organization is behind the event, so may anybody it has
    /// made an organizer — which is the whole point of the role, and the reason a committee does not
    /// have to share one login.
    /// </para>
    /// <para>
    /// Refused with a not-found rather than a forbidden, because a draft event the caller cannot
    /// manage should not be confirmed to exist.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireEventWriteAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        return await IsOrganizedByAsync(communityEvent, caller.Value, cancellationToken)
            ? caller
            : Result.Failure<UserId>(CommunityLifeErrors.NotEventOrganizer);
    }

    /// <summary>The same about any member, for a question that is not about whoever is asking.</summary>
    public async Task<bool> IsOrganizedByAsync(
        CommunityEvent communityEvent, UserId member, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        if (communityEvent.OrganizerUserId == member)
        {
            return true;
        }

        return communityEvent.OrganizationId is { } organizationId
            && (await _memberships.FindCurrentAsync(organizationId, member, cancellationToken))?.CanOrganize == true;
    }

    /// <summary>
    /// Whether the caller may read what an event's organizers read about it — its analytics. Its
    /// organizers may, and so may staff reviewing it.
    /// <para>
    /// <b>A read, and only a read.</b> No write handler may use this; a write goes through
    /// <see cref="RequireEventWriteAsync"/>, which staff never pass. The attendee list does not use
    /// it either — see the class summary.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireEventManagementReadAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        return IsStaff
            ? caller
            : await RequireEventWriteAsync(communityEvent, cancellationToken);
    }

    /// <summary>
    /// Whether the caller may take attendance at an event.
    /// <para>
    /// Deliberately wider than the write check: a volunteer may work a door without being able to
    /// edit anything. That is the whole reason <c>Volunteer</c> sits between <c>Member</c> and
    /// <c>Moderator</c> in the role order.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireCheckInAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        if (communityEvent.OrganizerUserId == caller.Value)
        {
            return caller;
        }

        if (communityEvent.OrganizationId is not { } organizationId)
        {
            return Result.Failure<UserId>(CommunityLifeErrors.NotEventOrganizer);
        }

        var membership = await _memberships.FindCurrentAsync(
            organizationId, caller.Value, cancellationToken);

        return membership?.CanTakeAttendance == true
            ? caller
            : Result.Failure<UserId>(CommunityLifeErrors.NotEventOrganizer);
    }

    /// <summary>
    /// Whether the caller may read an event at all.
    /// <para>
    /// Public and unlisted events resolve for anybody holding the link. A private one resolves only
    /// for somebody who may write to it. A members-only one resolves for the organizing
    /// organization's members and is refused to everybody else with a <em>forbidden</em> — the one
    /// place in the module that is not a not-found, because the event's existence is not the secret
    /// and a member told it does not exist would never learn that joining is how they get in.
    /// </para>
    /// <para>
    /// One whose organizer is waiting for their account to be deleted resolves only for somebody who answered
    /// it: it is on their own list, and that is where they take their answer back.
    /// </para>
    /// </summary>
    public async Task<Result> RequireEventReadAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        if (IsStaff)
        {
            return Result.Success();
        }

        if (await IsHiddenByLeavingAsync(communityEvent, cancellationToken)
            && !(CallerId is { } caller
                && await _rsvps.FindAsync(communityEvent.Id, caller, cancellationToken) is not null))
        {
            return Result.Failure(CommunityLifeErrors.EventNotFound);
        }

        if (communityEvent.ModerationState is CommunityLifeModerationState.Hidden
            or CommunityLifeModerationState.Suspended)
        {
            var owner = await RequireEventWriteAsync(communityEvent, cancellationToken);

            return owner.IsSuccess
                ? Result.Success()
                : Result.Failure(CommunityLifeErrors.EventNotFound);
        }

        switch (communityEvent.Visibility)
        {
            case EventVisibility.Public:
            case EventVisibility.Unlisted:
                return Result.Success();

            case EventVisibility.MembersOnly:
            {
                if (communityEvent.OrganizationId is not { } organizationId)
                {
                    return Result.Failure(CommunityLifeErrors.EventNotFound);
                }

                if (_currentUser.UserId is not { } userId)
                {
                    return Result.Failure(CommunityLifeErrors.EventNotMemberVisible);
                }

                var membership = await _memberships.FindCurrentAsync(
                    organizationId, userId, cancellationToken);

                return membership is not null
                    ? Result.Success()
                    : Result.Failure(CommunityLifeErrors.EventNotMemberVisible);
            }

            default:
            {
                var owner = await RequireEventWriteAsync(communityEvent, cancellationToken);

                return owner.IsSuccess
                    ? Result.Success()
                    : Result.Failure(CommunityLifeErrors.EventNotFound);
            }
        }
    }

    // ════════════════════════════════════════════════════════════════════════════════════════
    // Series scope
    // ════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Whether the caller may write to a repeating event.
    /// <para>
    /// The same rule as an event's, and deliberately the same rule rather than a similar one:
    /// somebody a church has made an organizer may run its weekly service exactly as they may run a
    /// one-off. A separate series role would mean a committee had to be granted two things to do one
    /// job, and would drift from the event check the first time either changed.
    /// </para>
    /// <para>
    /// Refused with a not-found, because a draft series the caller cannot manage should not be
    /// confirmed to exist.
    /// </para>
    /// </summary>
    public async Task<Result<UserId>> RequireSeriesWriteAsync(
        EventSeries series, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);

        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        if (series.OrganizerUserId == caller.Value)
        {
            return caller;
        }

        if (series.OrganizationId is not { } organizationId)
        {
            return Result.Failure<UserId>(CommunityLifeErrors.EventSeriesNotFound);
        }

        var membership = await _memberships.FindCurrentAsync(
            organizationId, caller.Value, cancellationToken);

        return membership?.CanOrganize == true
            ? caller
            : Result.Failure<UserId>(CommunityLifeErrors.EventSeriesNotFound);
    }

    /// <summary>
    /// Whether the caller may read a repeating event as its organizers do — every occurrence,
    /// including drafts, cancellations and the past. Its organizers may, and so may staff
    /// reviewing it.
    /// <para>
    /// <b>A read, and only a read.</b> No write handler may use this; a write goes through
    /// <see cref="RequireSeriesWriteAsync"/>, which staff never pass.
    /// </para>
    /// </summary>
    public async Task<bool> CanReadSeriesAsOrganizerAsync(
        EventSeries series, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);

        if (IsStaff)
        {
            return true;
        }

        var write = await RequireSeriesWriteAsync(series, cancellationToken);

        return write.IsSuccess;
    }

    /// <summary>
    /// Whether the caller may read a repeating event.
    /// <para>
    /// Mirrors the event read exactly, including the one deliberate departure: a members-only series
    /// is a forbidden rather than a not-found, because the body running it is plainly visible and a
    /// member told the pattern does not exist would never learn that joining is how they get in.
    /// </para>
    /// </summary>
    public async Task<Result> RequireSeriesReadAsync(
        EventSeries series, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(series);

        if (IsStaff)
        {
            return Result.Success();
        }

        if (await IsHiddenByLeavingAsync(series.OrganizerUserId, series.OrganizationId, cancellationToken))
        {
            return Result.Failure(CommunityLifeErrors.EventSeriesNotFound);
        }

        switch (series.Visibility)
        {
            case EventVisibility.Public:
            case EventVisibility.Unlisted:
                return Result.Success();

            case EventVisibility.MembersOnly:
            {
                if (series.OrganizationId is not { } organizationId)
                {
                    return Result.Failure(CommunityLifeErrors.EventSeriesNotFound);
                }

                if (_currentUser.UserId is not { } userId)
                {
                    return Result.Failure(CommunityLifeErrors.EventNotMemberVisible);
                }

                var membership = await _memberships.FindCurrentAsync(
                    organizationId, userId, cancellationToken);

                return membership is not null
                    ? Result.Success()
                    : Result.Failure(CommunityLifeErrors.EventNotMemberVisible);
            }

            default:
            {
                var owner = await RequireSeriesWriteAsync(series, cancellationToken);

                return owner.IsSuccess
                    ? Result.Success()
                    : Result.Failure(CommunityLifeErrors.EventSeriesNotFound);
            }
        }
    }

    /// <summary>
    /// The organizations the caller currently belongs to.
    /// <para>
    /// Resolved once per search and passed into the query filter, so a members-only event is
    /// visible to the right people without a join into the membership table on every row.
    /// </para>
    /// </summary>
    public async Task<IReadOnlyList<OrganizationId>> CallerOrganizationsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_currentUser.UserId is not { } userId)
        {
            return [];
        }

        var memberships = await _memberships.FindCurrentForMemberAsync(
            userId, limit: 100, cancellationToken);

        return [.. memberships.Select(membership => membership.OrganizationId)];
    }

    /// <summary>Requires the caller to hold a staff role. The moderation surface's first line.</summary>
    public Result<UserId> RequireStaff()
    {
        var caller = RequireCaller();

        if (caller.IsFailure)
        {
            return caller;
        }

        return IsStaff ? caller : Result.Failure<UserId>(CommunityLifeErrors.NotModerator);
    }
}
