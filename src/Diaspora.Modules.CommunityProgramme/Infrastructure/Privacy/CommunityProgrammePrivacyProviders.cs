using System.Security.Cryptography;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.Modules.CommunityProgramme.Application.Volunteering;
using Diaspora.Modules.CommunityProgramme.Domain.Announcements;
using Diaspora.Modules.CommunityProgramme.Domain.Communities;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Memberships;
using Diaspora.Modules.CommunityProgramme.Domain.Policies;
using Diaspora.Modules.CommunityProgramme.Domain.Polls;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Modules.CommunityProgramme.Domain.Volunteering;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;
using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.Modules.CommunityProgramme.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it reports.</summary>
internal static class CommunityProgrammePrivacy
{
    public const string Module = CommunityProgrammeModuleMetadata.Name;

    public const string PreferencesDataSet = "community preferences";
    public const string ParticipationsDataSet = "initiative participations";
    public const string NoticesDataSet = "community notices published";
    public const string UpdatesDataSet = "initiative updates posted";
    public const string InitiativesDataSet = "initiatives proposed or organised";

    public const string MembershipsDataSet = "community memberships";
    public const string CommunitiesWithMembersDataSet = "communities you own that have other members";
    public const string ProgrammeMembershipsDataSet = "programme memberships";
    public const string PaidMembershipsDataSet = "programme memberships you paid for";
    public const string OwnershipOffersDataSet = "offers to hand over a community";
    public const string ClosureRequestsDataSet = "requests to close a community";

    public const string VolunteerApplicationsDataSet = "volunteer applications";
    public const string VolunteerAssignmentsDataSet = "volunteer shifts and hours";
    public const string VolunteerCertificatesDataSet = "volunteer certificates";
    public const string OpportunitiesDataSet = "volunteer work you posted";
    public const string OpportunityDraftsDataSet = "volunteer work you drafted";

    public const string PollResponsesDataSet = "poll responses";
    public const string PollInvitationsDataSet = "poll invitations";
    public const string PollsDataSet = "polls you created";
    public const string UnansweredPollsDataSet = "polls you created that nobody else answered";
    public const string AnnouncementsDataSet = "announcements published";

    public const string AuditStampsDataSet = "authorship stamps on community, volunteering and poll records";

    /// <summary>What the page of a community only they belonged to says about its closing.</summary>
    public const string CommunityClosedReason = "The only person in it deleted their account.";

    /// <summary>What the owner of a community reads, whose offer of it was still waiting for an answer.</summary>
    public const string OfferDeclinedReason = "They deleted their account.";

    /// <summary>What a volunteer reads whose work was called off with the organisation.</summary>
    public const string OrganisationClosedReason = "The organisation has closed, so this is no longer happening.";

    /// <summary>What the history of a membership kept for its payment says about its end.</summary>
    public const string MembershipEndedReason = "The account was deleted.";

    public const string CommunitiesWithMembersReason =
        "Other members still belong to them, so your membership stays until somebody else is the owner.";
}

/// <summary>
/// Erases what a member left in a community, its governance and its initiatives (21 Oct 2026), and what they
/// did in programmes, volunteering, polls and announcements (22 Dec 2026, PR 4b).
/// <para>
/// <b>What is the member's own goes; what is the community's stays, without them in it.</b>
/// </para>
/// <list type="bullet">
///   <item>
///     <b>Deleted:</b> preferences, initiative participations, community memberships, unpaid programme
///     memberships, volunteer certificates, invitations to polls, the applications no shift came of, and the
///     polls and drafts nobody else took part in. Each ends through the domain first where somebody is
///     counting: a community has one member fewer, a pending application is withdrawn.
///   </item>
///   <item>
///     <b>Kept without them:</b> notices, updates, initiatives, announcements, the work they posted, polls
///     others answered, offers of a community and requests to close one. The link becomes
///     <see cref="UserId.Empty"/>, this module's own convention (Q1), which every reader renders as nobody
///     named. Where a unique index holds the link, as on an application, it becomes a surrogate of the
///     row's own.
///   </item>
///   <item>
///     <b>Poll answers stay in the count</b> and stop being anybody's, on an anonymous poll too: see
///     <see cref="PollResponse.ForgetVoter"/>. An anonymous poll's answers name no voter, so theirs are found
///     as the vote was guarded, by the fingerprint.
///   </item>
///   <item>
///     <b>Volunteering.</b> A shift still to come is given up, and whoever posted the work is told that they
///     need somebody else. The hours already confirmed stay the organization's, without the name. A shift that
///     was never confirmed is closed: confirming it later would issue a certificate to nobody.
///   </item>
///   <item>
///     <b>Kept as they are</b> (Q11): programme memberships a payment is bound to, ended and under the
///     member's identifier, for as long as the platform keeps financial records
///     (<see cref="IErasureRetention"/>).
///   </item>
/// </list>
/// <para>
/// <b>A community only they belong to is archived</b>, and says so to whoever still follows its link. Not
/// <c>CloseForDeletion</c>, which would announce the closure to the owner who has just been erased, and never
/// deleted: rules, notices and everybody's old memberships hang off it. One with other members in it is left as
/// it is; the account's deletion is refused while there is one.
/// </para>
/// <para>
/// <b>Work posted for an organization nobody is left to run is called off</b>, and everybody who had applied is
/// told, whoever posted it. CommunityLife has closed the organization by then, so this asks its directory who
/// else there is, which it can still answer (<see cref="IOrganizationDirectory.FindLeftWithNobodyAsync"/>).
/// </para>
/// <para>
/// <b>What they did to other people's records stays under their identifier</b>, as in every module: who decided
/// a request, who confirmed the hours, who reviewed a closure.
/// </para>
/// <para>
/// <b>Audit stamps last</b>, through the platform's <see cref="IAuditStampScrubber"/> rather than the change
/// tracker, because a tracked save re-stamps <c>ModifiedBy</c> with whoever is acting. On every audited table
/// this module has: a moderator's stamp is on other people's memberships, and a voter's was on the anonymous
/// answer that promised to hold no name.
/// </para>
/// </summary>
public sealed class CommunityProgrammeDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IAuditStampScrubber _stamps;
    private readonly IOrganizationDirectory _organizations;
    private readonly PollAudienceResolver _voters;
    private readonly IVolunteerOpportunityRepository _opportunities;
    private readonly IVolunteerApplicationRepository _applications;
    private readonly IVolunteerAssignmentRepository _assignments;
    private readonly IErasureRetention _retention;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public CommunityProgrammeDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        IAuditStampScrubber stamps,
        IOrganizationDirectory organizations,
        PollAudienceResolver voters,
        IVolunteerOpportunityRepository opportunities,
        IVolunteerApplicationRepository applications,
        IVolunteerAssignmentRepository assignments,
        IErasureRetention retention,
        IGuidGenerator guids,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(organizations);
        ArgumentNullException.ThrowIfNull(voters);
        ArgumentNullException.ThrowIfNull(opportunities);
        ArgumentNullException.ThrowIfNull(applications);
        ArgumentNullException.ThrowIfNull(assignments);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(guids);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _stamps = stamps;
        _organizations = organizations;
        _voters = voters;
        _opportunities = opportunities;
        _applications = applications;
        _assignments = assignments;
        _retention = retention;
        _guids = guids;
        _clock = clock;
    }

    public string Module => CommunityProgrammePrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        if (plan.EndsAnything)
        {
            await EndAsync(member, plan, cancellationToken);
        }

        if (plan.Recounted.Count > 0)
        {
            await RecountAsync(plan, cancellationToken);
        }

        if (plan.RemovesAnything)
        {
            await RemoveAsync(member, plan, cancellationToken);
        }

        // Last, and not through the tracker: a tracked save would stamp ModifiedBy again with whoever is
        // acting. During an account erasure that is nobody (IErasureContext), but this provider can be
        // asked directly too.
        await ScrubStampsAsync(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>
    /// The first phase: everything still going ends through the domain, while the rows are there to say what
    /// they were, and the save sends the news to whoever is owed it.
    /// </summary>
    private Task EndAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            () =>
            {
                EndCommunities(member, plan, now);
                EndVolunteering(plan, now);

                foreach (var membership in plan.ProgrammeMembershipsEnded)
                {
                    // A payment that is still being taken can only fail or succeed; one the platform has
                    // stopped waiting for has failed.
                    if (membership.Status == ProgrammeMembershipStatus.PaymentPending)
                    {
                        End(membership, ProgrammeMembershipStatus.PaymentFailed, now);
                    }

                    End(membership, ProgrammeMembershipStatus.Cancelled, now);
                }

                return Task.CompletedTask;
            },
            cancellationToken);
    }

    private void End(ProgrammeMembership membership, ProgrammeMembershipStatus status, DateTimeOffset now) =>
        membership.MoveTo(
            status,
            _guids.NewSequentialGuid(),
            now,
            MembershipActor.System,
            reason: CommunityProgrammePrivacy.MembershipEndedReason);

    /// <summary>
    /// The member's standing in each community, and what was open between them and the people who run it.
    /// </summary>
    private static void EndCommunities(UserId member, Plan plan, DateTimeOffset now)
    {
        foreach (var community in plan.CommunitiesArchived)
        {
            community.Archive(CommunityProgrammePrivacy.CommunityClosedReason);
        }

        foreach (var membership in plan.CommunityMemberships)
        {
            if (membership.IsCurrentMember)
            {
                plan.CommunityOf(membership)?.RecordMemberLeft();
            }

            // An owner cannot leave, and this one has nobody to leave it to: the community is archived, and
            // the row simply goes.
            if (!membership.Holds(CommunityMembershipRole.Owner) && membership.Leave(now).IsFailure)
            {
                membership.Unfollow();
            }
        }

        foreach (var offer in plan.OffersOpen)
        {
            if (offer.OfferedBy == member)
            {
                offer.Withdraw(now);
            }
            else if (offer.HasLapsed(now))
            {
                offer.Expire(now);
            }
            else
            {
                // The owner is told, and can ask somebody else.
                offer.Decline(
                    now, CommunityProgrammePrivacy.OfferDeclinedReason, plan.CommunityName(offer.CommunityId));
            }
        }

        foreach (var request in plan.ClosureRequests.Where(request => request.IsOpen))
        {
            request.Withdraw(now);
        }
    }

    /// <summary>
    /// Their own shifts and applications, then the work of an organization that is closing with them: every
    /// applicant is told, one still waiting that the answer is no, one already accepted that it is off.
    /// </summary>
    private static void EndVolunteering(Plan plan, DateTimeOffset now)
    {
        foreach (var assignment in plan.Assignments.Where(assignment => !assignment.IsTerminal))
        {
            assignment.Withdraw(now);
        }

        foreach (var application in plan.Applications.Where(application => !application.IsTerminal))
        {
            application.MoveTo(
                application.Status == VolunteerApplicationStatus.Draft
                    ? VolunteerApplicationStatus.Cancelled
                    : VolunteerApplicationStatus.Withdrawn,
                now);
        }

        foreach (var opportunity in plan.OpportunitiesClosed)
        {
            opportunity.MoveTo(VolunteerOpportunityStatus.Cancelled, now);
        }

        foreach (var assignment in plan.AssignmentsClosed)
        {
            assignment.MoveTo(VolunteerAssignmentStatus.Cancelled, now);
        }

        foreach (var application in plan.ApplicationsClosed)
        {
            application.MoveTo(
                application.IsPending ? VolunteerApplicationStatus.Rejected : VolunteerApplicationStatus.Cancelled,
                now,

                // Decided by nobody in particular; a draft was never sent, so nobody is told about one.
                application.Status == VolunteerApplicationStatus.Draft ? null : UserId.Empty,
                CommunityProgrammePrivacy.OrganisationClosedReason);
        }
    }

    /// <summary>
    /// The second phase: the places given up are counted, from the rows the first one ended, so that the work
    /// says how many people it still needs.
    /// <para>
    /// <b>Before those rows go, which it does not need them to have done</b>: only a live or a completed one is
    /// counted. No sweep counts volunteer places again, so a run that stopped between the two has to find the
    /// rows, or the work would show a place taken for good.
    /// </para>
    /// </summary>
    private Task RecountAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var opportunity in plan.Recounted)
                {
                    await VolunteerReconciliation.ReconcileAsync(
                        opportunity, _opportunities, _applications, _assignments, _clock, cancellationToken);
                }
            },
            cancellationToken);

    /// <summary>The third phase: what is theirs goes, and what stays stops naming them.</summary>
    private Task RemoveAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                _dbContext.Set<CommunityMemberPreferences>().RemoveRange(plan.Preferences);
                _dbContext.Set<CommunityInitiativeParticipant>().RemoveRange(plan.Participations);
                _dbContext.Set<CommunityMembership>().RemoveRange(plan.CommunityMemberships);
                _dbContext.Set<ProgrammeMembership>().RemoveRange(plan.ProgrammeMembershipsRemoved);
                _dbContext.Set<VolunteerApplication>().RemoveRange(plan.ApplicationsRemoved);
                _dbContext.Set<VolunteerCertificate>().RemoveRange(plan.Certificates);
                _dbContext.Set<PollResponse>().RemoveRange(plan.ResponsesRemoved);
                _purge.PurgeRange(plan.PollsPurged);
                _purge.PurgeRange(plan.OpportunitiesPurged);

                plan.Notices.ForEach(notice => notice.ForgetPublisher());
                plan.Updates.ForEach(update => update.ForgetAuthor());
                plan.Initiatives.ForEach(initiative => initiative.ForgetMember(member));
                plan.Announcements.ForEach(announcement => announcement.ForgetPublisher());
                plan.Offers.ForEach(offer => offer.ForgetMember(member));
                plan.ClosureRequests.ForEach(request => request.ForgetRequester());
                plan.OpportunitiesKept.ForEach(opportunity => opportunity.ForgetCreator());
                plan.PollsKept.ForEach(poll => poll.ForgetCreator());
                plan.PollsInvitedTo.ForEach(poll => poll.ForgetInvitee(member));
                plan.ApplicationsKept.ForEach(application => application.ForgetVolunteer());
                plan.Assignments.ForEach(assignment => assignment.ForgetVolunteer());
                plan.ResponsesKept.ForEach(response => response.ForgetVoter(UnrelatedFingerprint()));

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// A value of the shape a fingerprint has, computed from nothing: the vote stays one vote on the unique
    /// index, and there is nobody it can be computed back from.
    /// </summary>
    private static string UnrelatedFingerprint() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes));

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var userId = member.Value;

        var plan = new Plan
        {
            Preferences = await Read<CommunityMemberPreferences>(tracking)
                .Where(row => row.MemberId == member)
                .ToListAsync(cancellationToken),
            Participations = await Read<CommunityInitiativeParticipant>(tracking)
                .Where(row => row.MemberId == member)
                .ToListAsync(cancellationToken),
            Notices = await Read<CommunityNotice>(tracking)
                .Where(row => row.PublishedBy == member)
                .ToListAsync(cancellationToken),
            Updates = await Read<CommunityInitiativeUpdate>(tracking)
                .Where(row => row.AuthorId == member)
                .ToListAsync(cancellationToken),
            Initiatives = await Read<CommunityInitiative>(tracking)
                .Where(row => row.ProposedBy == member || row.OrganiserIds.Contains(userId))
                .ToListAsync(cancellationToken),
            Announcements = await Read<CommunityAnnouncement>(tracking)
                .Where(row => row.PublishedByUserId == member)
                .ToListAsync(cancellationToken),
            Offers = await Read<CommunityOwnershipTransfer>(tracking)
                .Where(row => row.OfferedBy == member || row.OfferedTo == member)
                .ToListAsync(cancellationToken),
            ClosureRequests = await Read<CommunityDeletionRequest>(tracking)
                .Where(row => row.RequestedBy == member)
                .ToListAsync(cancellationToken),
            Certificates = await Read<VolunteerCertificate>(tracking)
                .Where(row => row.VolunteerUserId == member)
                .ToListAsync(cancellationToken),
        };

        await PlanCommunitiesAsync(plan, member, tracking, cancellationToken);
        await PlanProgrammesAsync(plan, member, tracking, cancellationToken);
        await PlanVolunteeringAsync(plan, member, tracking, cancellationToken);
        await PlanPollsAsync(plan, member, tracking, cancellationToken);

        // Of the rows that stay: one that goes takes its stamps with it. Counted here for the erasure as well,
        // because its own saves clear the last-changed stamp on every row they touch before the scrub is
        // reached, and the member would be shown one number and given another.
        plan.Stamped = await CountStampsAsync(userId, cancellationToken) - plan.Removed.Count(row => Names(row, userId));

        return plan;
    }

    private async Task PlanCommunitiesAsync(
        Plan plan, UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var memberships = await Read<CommunityMembership>(tracking)
            .Where(row => row.MemberId == member)
            .ToListAsync(cancellationToken);

        // The communities the member is counted in, and those an open offer names in its answer.
        var ids = memberships.Where(row => row.IsCurrentMember).Select(row => row.CommunityId)
            .Concat(plan.OffersOpen.Select(offer => offer.CommunityId))
            .Distinct()
            .ToList();

        plan.Communities = ids.Count == 0
            ? []
            : await Read<CommunityAggregate>(tracking)
                .Where(row => ids.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, cancellationToken);

        var owned = memberships
            .Where(row => row.IsCurrentMember && row.Holds(CommunityMembershipRole.Owner))
            .Where(row => plan.CommunityOf(row) is { } community && community.Status != CommunityStatus.Archived)
            .Select(row => row.CommunityId)
            .ToList();

        var withOthers = owned.Count == 0
            ? []
            : (await _dbContext.Set<CommunityMembership>().AsNoTracking()
                    .Where(row => owned.Contains(row.CommunityId)
                                  && row.MemberId != member
                                  && (row.State == CommunityMembershipState.Member
                                      || row.State == CommunityMembershipState.VerifiedMember))
                    .Select(row => row.CommunityId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();

        plan.CommunityMemberships = memberships.Where(row => !withOthers.Contains(row.CommunityId)).ToList();
        plan.CommunitiesWithMembers = withOthers.Count;
        plan.CommunitiesArchived = owned
            .Where(id => !withOthers.Contains(id))
            .Select(id => plan.Communities[id])
            .ToList();
    }

    private async Task PlanProgrammesAsync(
        Plan plan, UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var memberships = await Read<ProgrammeMembership>(tracking)
            .Where(row => row.MemberUserId == member)
            .ToListAsync(cancellationToken);

        plan.ProgrammeMembershipsEnded = memberships.Where(row => !row.IsTerminal).ToList();
        plan.ProgrammeMembershipsRemoved = memberships.Where(row => row.PaymentIntentId is null).ToList();
        plan.PaidMemberships = memberships.Count(row => row.PaymentIntentId is not null);
    }

    private async Task PlanVolunteeringAsync(
        Plan plan, UserId member, bool tracking, CancellationToken cancellationToken)
    {
        plan.Applications = await Read<VolunteerApplication>(tracking)
            .Where(row => row.VolunteerUserId == member)
            .ToListAsync(cancellationToken);

        plan.Assignments = await Read<VolunteerAssignment>(tracking)
            .Where(row => row.VolunteerUserId == member)
            .ToListAsync(cancellationToken);

        // The shift is the organization's record and points at the application it came from.
        var ledToAShift = plan.Assignments.Select(row => row.ApplicationId).ToHashSet();

        plan.ApplicationsKept = plan.Applications.Where(row => ledToAShift.Contains(row.Id)).ToList();
        plan.ApplicationsRemoved = plan.Applications.Except(plan.ApplicationsKept).ToList();

        var posted = await Read<VolunteerOpportunity>(tracking)
            .Where(row => row.CreatedByUserId == member)
            .ToListAsync(cancellationToken);

        var left = await _organizations.FindLeftWithNobodyAsync(
            member.Value, [.. posted.Select(row => row.OrganizationId).Distinct()], cancellationToken);

        var work = left.Count == 0
            ? []
            : await Read<VolunteerOpportunity>(tracking)
                .Where(row => left.Contains(row.OrganizationId))
                .ToListAsync(cancellationToken);

        var workIds = work.Select(row => row.Id).ToList();

        var applications = workIds.Count == 0
            ? []
            : await Read<VolunteerApplication>(tracking)
                .Where(row => workIds.Contains(row.OpportunityId) && row.VolunteerUserId != member)
                .ToListAsync(cancellationToken);

        var appliedFor = applications.Select(row => row.OpportunityId).ToHashSet();

        // Never announced, or deleted, and nobody answered it: theirs alone, with nobody left to finish it.
        plan.OpportunitiesPurged = work
            .Where(row => row.CreatedByUserId == member
                          && (row.PublishedAt is null || row.IsDeleted)
                          && !appliedFor.Contains(row.Id))
            .ToList();

        plan.OpportunitiesKept = posted.Except(plan.OpportunitiesPurged).ToList();

        var now = _clock.UtcNow;

        plan.OpportunitiesClosed = work.Except(plan.OpportunitiesPurged)
            .Where(row => !row.IsDeleted
                          && row.Status is not (VolunteerOpportunityStatus.Cancelled or VolunteerOpportunityStatus.Completed)
                          && !(row.EndsAt <= now))
            .ToList();

        var closed = plan.OpportunitiesClosed.Select(row => row.Id).ToHashSet();

        plan.ApplicationsClosed = applications
            .Where(row => closed.Contains(row.OpportunityId) && !row.IsTerminal)
            .ToList();

        plan.AssignmentsClosed = closed.Count == 0
            ? []
            : (await Read<VolunteerAssignment>(tracking)
                    .Where(row => workIds.Contains(row.OpportunityId) && row.VolunteerUserId != member)
                    .ToListAsync(cancellationToken))
                .Where(row => closed.Contains(row.OpportunityId) && !row.IsTerminal)
                .ToList();

        var purged = plan.OpportunitiesPurged.Select(row => row.Id).ToHashSet();

        // From every row of theirs, and not only those this run ends: an earlier one may have ended them, or
        // called the work off, and stopped before it counted.
        plan.Recounted = plan.Applications.Select(row => row.OpportunityId)
            .Concat(plan.Assignments.Select(row => row.OpportunityId))
            .Concat(work
                .Where(row => closed.Contains(row.Id)
                              || (row.Status == VolunteerOpportunityStatus.Cancelled
                                  && row.FilledCount + row.WaitlistCount > 0))
                .Select(row => row.Id))
            .Where(id => !purged.Contains(id))
            .Distinct()
            .ToList();
    }

    private async Task PlanPollsAsync(
        Plan plan, UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var created = await Read<CommunityPoll>(tracking)
            .Where(row => row.CreatedByUserId == member)
            .ToListAsync(cancellationToken);

        var createdIds = created.Select(row => row.Id).ToList();

        // An answer to an anonymous poll carries no voter. Theirs are the ones guarded by the fingerprint
        // computed for them on that poll, which nothing but the identifier and the deployment's key makes.
        var anonymous = await _dbContext.Set<CommunityPoll>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.IsAnonymous)
            .Select(row => row.Id)
            .ToListAsync(cancellationToken);

        var prints = anonymous.Select(id => _voters.Fingerprint(id, member)).ToHashSet(StringComparer.Ordinal);

        var responses = await Read<PollResponse>(tracking)
            .Where(row => row.VoterUserId == member || prints.Contains(row.VoterFingerprint))
            .ToListAsync(cancellationToken);

        var theirs = responses.Select(row => row.Id).ToHashSet();

        var answeredByOthers = createdIds.Count == 0
            ? []
            : (await _dbContext.Set<PollResponse>().AsNoTracking()
                    .Where(row => createdIds.Contains(row.PollId))
                    .Select(row => new { row.Id, row.PollId })
                    .ToListAsync(cancellationToken))
                .Where(row => !theirs.Contains(row.Id))
                .Select(row => row.PollId)
                .ToHashSet();

        plan.PollsPurged = created.Where(row => !answeredByOthers.Contains(row.Id)).ToList();
        plan.PollsKept = created.Except(plan.PollsPurged).ToList();

        var purged = plan.PollsPurged.Select(row => row.Id).ToHashSet();

        plan.ResponsesRemoved = responses.Where(row => purged.Contains(row.PollId)).ToList();
        plan.ResponsesKept = responses.Except(plan.ResponsesRemoved).ToList();

        plan.PollsInvitedTo = (await Read<CommunityPoll>(tracking)
                .Where(row => row.Invitees.Any(invitee => invitee.UserId == member))
                .ToListAsync(cancellationToken))
            .Where(row => !purged.Contains(row.Id))
            .ToList();
    }

    /// <summary>Every row of one kind, deleted ones included.</summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The authorship stamps ────────────────────────────────────────────────────────────────

    private Task<int> CountStampsAsync(Guid userId, CancellationToken cancellationToken) =>
        OnEveryAuditedTableAsync(new Counting(_stamps, userId), cancellationToken);

    /// <summary>
    /// Clears the stamps naming the member on every audited table the module has, through the platform's
    /// scrubber: a plain <c>col = NULL</c> by key that does not pass through the audit stamping a tracked save
    /// applies. A stamp naming somebody else is kept.
    /// </summary>
    private Task<int> ScrubStampsAsync(Guid userId, CancellationToken cancellationToken) =>
        OnEveryAuditedTableAsync(new Scrubbing(_stamps, userId), cancellationToken);

    /// <summary>
    /// The tables, once, for the count and for the scrub. <c>CommunityProgrammeErasureTests</c> asserts that
    /// the model holds no other audited type of this module's.
    /// </summary>
    private static async Task<int> OnEveryAuditedTableAsync(IStampVisitor visitor, CancellationToken cancellationToken) =>
        await visitor.VisitAsync<CommunityAggregate>(cancellationToken)
        + await visitor.VisitAsync<CommunityMembership>(cancellationToken)
        + await visitor.VisitAsync<CommunityMemberPreferences>(cancellationToken)
        + await visitor.VisitAsync<CommunityRule>(cancellationToken)
        + await visitor.VisitAsync<CommunityNotice>(cancellationToken)
        + await visitor.VisitAsync<CommunityInitiative>(cancellationToken)
        + await visitor.VisitAsync<CommunityInitiativeParticipant>(cancellationToken)
        + await visitor.VisitAsync<CommunityInitiativeUpdate>(cancellationToken)
        + await visitor.VisitAsync<CommunityOwnershipTransfer>(cancellationToken)
        + await visitor.VisitAsync<CommunityDeletionRequest>(cancellationToken)
        + await visitor.VisitAsync<MembershipProgramme>(cancellationToken)
        + await visitor.VisitAsync<ProgrammeMembership>(cancellationToken)
        + await visitor.VisitAsync<VolunteerOpportunity>(cancellationToken)
        + await visitor.VisitAsync<VolunteerApplication>(cancellationToken)
        + await visitor.VisitAsync<VolunteerAssignment>(cancellationToken)
        + await visitor.VisitAsync<VolunteerCertificate>(cancellationToken)
        + await visitor.VisitAsync<CommunityPoll>(cancellationToken)
        + await visitor.VisitAsync<PollResponse>(cancellationToken)
        + await visitor.VisitAsync<CommunityAnnouncement>(cancellationToken);

    private interface IStampVisitor
    {
        Task<int> VisitAsync<TEntity>(CancellationToken cancellationToken)
            where TEntity : class, IAuditableEntity;
    }

    private sealed class Counting(IAuditStampScrubber stamps, Guid userId) : IStampVisitor
    {
        public Task<int> VisitAsync<TEntity>(CancellationToken cancellationToken)
            where TEntity : class, IAuditableEntity =>
            stamps.CountAsync<TEntity>(userId, cancellationToken);
    }

    private sealed class Scrubbing(IAuditStampScrubber stamps, Guid userId) : IStampVisitor
    {
        public Task<int> VisitAsync<TEntity>(CancellationToken cancellationToken)
            where TEntity : class, IAuditableEntity =>
            stamps.ScrubAsync<TEntity>(userId, cancellationToken);
    }

    /// <summary>Whether any stamp on a row in hand names the member, as the scrubber matches them.</summary>
    private static bool Names(IAuditableEntity row, Guid userId)
    {
        var stamp = userId.ToString();

        return Holds(row.CreatedBy) || Holds(row.ModifiedBy) || (row is ISoftDeletable deletable && Holds(deletable.DeletedBy));

        bool Holds(string? value) => value?.Contains(stamp, StringComparison.Ordinal) == true;
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(CommunityProgrammePrivacy.PreferencesDataSet, plan.Preferences.Count),
        Deleted(CommunityProgrammePrivacy.ParticipationsDataSet, plan.Participations.Count),
        Anonymized(CommunityProgrammePrivacy.NoticesDataSet, plan.Notices.Count),
        Anonymized(CommunityProgrammePrivacy.UpdatesDataSet, plan.Updates.Count),
        Anonymized(CommunityProgrammePrivacy.InitiativesDataSet, plan.Initiatives.Count),
        Deleted(CommunityProgrammePrivacy.MembershipsDataSet, plan.CommunityMemberships.Count),
        Retained(
            CommunityProgrammePrivacy.CommunitiesWithMembersDataSet,
            plan.CommunitiesWithMembers,
            CommunityProgrammePrivacy.CommunitiesWithMembersReason),
        Deleted(CommunityProgrammePrivacy.ProgrammeMembershipsDataSet, plan.ProgrammeMembershipsRemoved.Count),
        KeptUntil.FinancialPeriodEnds(
            _retention,
            CommunityProgrammePrivacy.Module,
            CommunityProgrammePrivacy.PaidMembershipsDataSet,
            plan.PaidMemberships),
        Anonymized(CommunityProgrammePrivacy.OwnershipOffersDataSet, plan.Offers.Count),
        Anonymized(CommunityProgrammePrivacy.ClosureRequestsDataSet, plan.ClosureRequests.Count),
        Deleted(CommunityProgrammePrivacy.VolunteerApplicationsDataSet, plan.ApplicationsRemoved.Count),
        Anonymized(
            CommunityProgrammePrivacy.VolunteerAssignmentsDataSet, plan.Assignments.Count),
        Deleted(CommunityProgrammePrivacy.VolunteerCertificatesDataSet, plan.Certificates.Count),
        Anonymized(CommunityProgrammePrivacy.OpportunitiesDataSet, plan.OpportunitiesKept.Count),
        Deleted(CommunityProgrammePrivacy.OpportunityDraftsDataSet, plan.OpportunitiesPurged.Count),
        Anonymized(CommunityProgrammePrivacy.PollResponsesDataSet, plan.ResponsesKept.Count),
        Deleted(CommunityProgrammePrivacy.PollInvitationsDataSet, plan.PollsInvitedTo.Count),
        Anonymized(CommunityProgrammePrivacy.PollsDataSet, plan.PollsKept.Count),
        Deleted(CommunityProgrammePrivacy.UnansweredPollsDataSet, plan.PollsPurged.Count),
        Anonymized(CommunityProgrammePrivacy.AnnouncementsDataSet, plan.Announcements.Count),
        Anonymized(CommunityProgrammePrivacy.AuditStampsDataSet, plan.Stamped),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(CommunityProgrammePrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(CommunityProgrammePrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept as it is, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(CommunityProgrammePrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(CommunityProgrammePrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<CommunityMemberPreferences> Preferences { get; init; }

        public required List<CommunityInitiativeParticipant> Participations { get; init; }

        public required List<CommunityNotice> Notices { get; init; }

        public required List<CommunityInitiativeUpdate> Updates { get; init; }

        public required List<CommunityInitiative> Initiatives { get; init; }

        public required List<CommunityAnnouncement> Announcements { get; init; }

        public required List<CommunityOwnershipTransfer> Offers { get; init; }

        public required List<CommunityDeletionRequest> ClosureRequests { get; init; }

        public required List<VolunteerCertificate> Certificates { get; init; }

        /// <summary>The communities their standing or an open offer is about.</summary>
        public Dictionary<CommunityId, CommunityAggregate> Communities { get; set; } = [];

        /// <summary>Every membership but the ones that own a community other people are in.</summary>
        public List<CommunityMembership> CommunityMemberships { get; set; } = [];

        public int CommunitiesWithMembers { get; set; }

        public List<CommunityAggregate> CommunitiesArchived { get; set; } = [];

        public List<ProgrammeMembership> ProgrammeMembershipsEnded { get; set; } = [];

        public List<ProgrammeMembership> ProgrammeMembershipsRemoved { get; set; } = [];

        public int PaidMemberships { get; set; }

        public List<VolunteerApplication> Applications { get; set; } = [];

        /// <summary>The applications a shift points at, which stay with it.</summary>
        public List<VolunteerApplication> ApplicationsKept { get; set; } = [];

        public List<VolunteerApplication> ApplicationsRemoved { get; set; } = [];

        public List<VolunteerAssignment> Assignments { get; set; } = [];

        public List<VolunteerOpportunity> OpportunitiesKept { get; set; } = [];

        public List<VolunteerOpportunity> OpportunitiesPurged { get; set; } = [];

        /// <summary>Work called off with its organization, whoever posted it, and other people's part in it.</summary>
        public List<VolunteerOpportunity> OpportunitiesClosed { get; set; } = [];

        public List<VolunteerApplication> ApplicationsClosed { get; set; } = [];

        public List<VolunteerAssignment> AssignmentsClosed { get; set; } = [];

        /// <summary>The work whose places this erasure gives back.</summary>
        public List<VolunteerOpportunityId> Recounted { get; set; } = [];

        public List<PollResponse> ResponsesKept { get; set; } = [];

        public List<PollResponse> ResponsesRemoved { get; set; } = [];

        public List<CommunityPoll> PollsKept { get; set; } = [];

        public List<CommunityPoll> PollsPurged { get; set; } = [];

        public List<CommunityPoll> PollsInvitedTo { get; set; } = [];

        /// <summary>How many of the rows that stay are stamped with the member.</summary>
        public int Stamped { get; set; }

        public IEnumerable<CommunityOwnershipTransfer> OffersOpen => Offers.Where(offer => offer.IsOpen);

        public CommunityAggregate? CommunityOf(CommunityMembership membership) =>
            Communities.GetValueOrDefault(membership.CommunityId);

        public string CommunityName(CommunityId id) => Communities.GetValueOrDefault(id)?.Name ?? string.Empty;

        /// <summary>Every row that goes, for the stamps that go with it.</summary>
        public IEnumerable<IAuditableEntity> Removed =>
        [
            .. Preferences, .. Participations, .. CommunityMemberships, .. ProgrammeMembershipsRemoved,
            .. ApplicationsRemoved, .. Certificates, .. ResponsesRemoved, .. PollsPurged, .. OpportunitiesPurged
        ];

        public bool EndsAnything =>
            CommunitiesArchived.Count + CommunityMemberships.Count + ProgrammeMembershipsEnded.Count
            + OpportunitiesClosed.Count + ApplicationsClosed.Count + AssignmentsClosed.Count > 0
            || OffersOpen.Any()
            || ClosureRequests.Exists(request => request.IsOpen)
            || Applications.Exists(application => !application.IsTerminal)
            || Assignments.Exists(assignment => !assignment.IsTerminal);

        public bool RemovesAnything =>
            Preferences.Count + Participations.Count + Notices.Count + Updates.Count + Initiatives.Count
            + Announcements.Count + Offers.Count + ClosureRequests.Count + Certificates.Count
            + CommunityMemberships.Count + ProgrammeMembershipsRemoved.Count + Applications.Count + Assignments.Count
            + OpportunitiesKept.Count + OpportunitiesPurged.Count + ResponsesKept.Count + ResponsesRemoved.Count
            + PollsKept.Count + PollsPurged.Count + PollsInvitedTo.Count > 0;
    }
}

/// <summary>
/// Gives a member back what they put into community governance and initiatives (21 Oct 2026), and into
/// programmes, volunteering, polls and announcements (22 Dec 2026, PR 4b).
/// <para>
/// What they contributed, which is the line the export contract draws: their preferences as they
/// set them, the communities and programmes they belong to, the initiatives they joined, what they wrote,
/// posted, asked and answered, the work they volunteered for and the hours confirmed. Not participant counts,
/// not other people's names, and not the capability set the platform derived for them.
/// </para>
/// <para>
/// <b>An answer to an anonymous poll is not in it.</b> The poll promised to keep no record of who answered,
/// and handing the answer back would be the record.
/// </para>
/// </summary>
public sealed class CommunityProgrammeDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public CommunityProgrammeDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => CommunityProgrammePrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var sections = new List<ExportSection>();

        var preferences = await _dbContext.Set<CommunityMemberPreferences>().IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.MemberId == member, cancellationToken);

        if (preferences is not null)
        {
            sections.Add(Section(CommunityProgrammePrivacy.PreferencesDataSet,
            [
                new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["crossCommunityDiscoveryEnabled"] = preferences.CrossCommunityDiscoveryEnabled,
                    ["showPrimaryCommunityOnProfile"] = preferences.ShowPrimaryCommunityOnProfile,
                    ["showInterestedCommunitiesOnProfile"] = preferences.ShowInterestedCommunitiesOnProfile,
                    ["showCommunityRolesOnProfile"] = preferences.ShowCommunityRolesOnProfile,
                    ["defaultMembershipVisibility"] = preferences.DefaultMembershipVisibility.ToString(),
                    ["preferredContentLanguage"] = preferences.PreferredContentLanguage,
                    ["notifications"] = preferences.Notifications
                        .Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["categoryKey"] = row.CategoryKey,
                            ["scope"] = row.Scope,
                            ["communityIds"] = row.CommunityIds.ToList(),
                        })
                        .ToList(),
                    ["updatedAt"] = preferences.ModifiedAt ?? preferences.CreatedAt,
                },
            ]));
        }

        var participations = await (
                from participant in _dbContext.Set<CommunityInitiativeParticipant>().IgnoreQueryFilters()
                join initiative in _dbContext.Set<CommunityInitiative>().IgnoreQueryFilters()
                    on participant.InitiativeId equals initiative.Id
                where participant.MemberId == member
                orderby participant.JoinedAt
                select new { participant.CommunityId, participant.InitiativeId, initiative.Title, participant.JoinedAt })
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.ParticipationsDataSet,
        [
            .. participations.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["communityId"] = row.CommunityId.Value,
                ["initiativeId"] = row.InitiativeId.Value,
                ["initiativeTitle"] = row.Title,
                ["joinedAt"] = row.JoinedAt,
            }),
        ]));

        var notices = await _dbContext.Set<CommunityNotice>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.PublishedBy == member)
            .OrderBy(row => row.PublishedAt)
            .ToListAsync(cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.NoticesDataSet,
        [
            .. notices.Select(notice => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["noticeId"] = notice.Id.Value,
                ["communityId"] = notice.CommunityId.Value,
                ["title"] = notice.Title,
                ["body"] = notice.Body,
                ["publishedAs"] = notice.PublishedByRole,
                ["publishedAt"] = notice.PublishedAt,
                ["expiresAt"] = notice.ExpiresAt,
                ["isPinned"] = notice.IsPinned,
            }),
        ]));

        var updates = await _dbContext.Set<CommunityInitiativeUpdate>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.AuthorId == member)
            .OrderBy(row => row.PostedAt)
            .ToListAsync(cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.UpdatesDataSet,
        [
            .. updates.Select(update => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["updateId"] = update.Id.Value,
                ["communityId"] = update.CommunityId.Value,
                ["initiativeId"] = update.InitiativeId.Value,
                ["title"] = update.Title,
                ["body"] = update.Body,
                ["postedAt"] = update.PostedAt,
            }),
        ]));

        var initiatives = await _dbContext.Set<CommunityInitiative>().IgnoreQueryFilters()
            .AsNoTracking()
            .Where(row => row.ProposedBy == member || row.OrganiserIds.Contains(userId))
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.InitiativesDataSet,
        [
            .. initiatives.Select(initiative => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["initiativeId"] = initiative.Id.Value,
                ["communityId"] = initiative.CommunityId.Value,
                ["title"] = initiative.Title,
                ["description"] = initiative.Description,
                ["status"] = initiative.Status.ToString(),
                ["targetDate"] = initiative.TargetDate,
                ["proposedByYou"] = initiative.ProposedBy == member,
                ["youOrganise"] = initiative.OrganiserIds.Contains(userId),
                ["createdAt"] = initiative.CreatedAt,
            }),
        ]));

        await AddBelongingAsync(sections, member, cancellationToken);
        await AddVolunteeringAsync(sections, member, cancellationToken);
        await AddPollsAndAnnouncementsAsync(sections, member, cancellationToken);

        return sections;
    }

    /// <summary>The communities and programmes they belong to, and what they asked about running one.</summary>
    private async Task AddBelongingAsync(
        List<ExportSection> sections, UserId member, CancellationToken cancellationToken)
    {
        var memberships = await _dbContext.Set<CommunityMembership>().AsNoTracking()
            .Where(row => row.MemberId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var programme = await _dbContext.Set<ProgrammeMembership>().AsNoTracking()
            .Where(row => row.MemberUserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var offers = await _dbContext.Set<CommunityOwnershipTransfer>().AsNoTracking()
            .Where(row => row.OfferedBy == member || row.OfferedTo == member)
            .OrderBy(row => row.OfferedAt)
            .ToListAsync(cancellationToken);

        var requests = await _dbContext.Set<CommunityDeletionRequest>().AsNoTracking()
            .Where(row => row.RequestedBy == member)
            .OrderBy(row => row.RequestedAt)
            .ToListAsync(cancellationToken);

        var ids = memberships.Select(row => row.CommunityId)
            .Concat(offers.Select(row => row.CommunityId))
            .Concat(requests.Select(row => row.CommunityId))
            .Distinct()
            .ToList();

        var names = ids.Count == 0
            ? []
            : await _dbContext.Set<CommunityAggregate>().AsNoTracking()
                .Where(row => ids.Contains(row.Id))
                .ToDictionaryAsync(row => row.Id, row => row.Name, cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.MembershipsDataSet,
        [
            .. memberships.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["communityId"] = row.CommunityId.Value,
                ["community"] = names.GetValueOrDefault(row.CommunityId),
                ["state"] = row.State.ToString(),
                ["roles"] = row.Roles.ToList(),
                ["visibility"] = row.Visibility.ToString(),
                ["isPrimary"] = row.IsPrimary,
                ["joinedAt"] = row.JoinedAt,
                ["verifiedAt"] = row.VerifiedAt,
                ["endedAt"] = row.EndedAt,
                ["decisionReason"] = row.DecisionReason,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.ProgrammeMembershipsDataSet,
        [
            .. programme.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["membershipId"] = row.Id.Value,
                ["organisationId"] = row.OrganizationId,
                ["tierId"] = row.TierId.Value,
                ["status"] = row.Status.ToString(),
                ["submittedAt"] = row.SubmittedAt,
                ["decidedAt"] = row.DecidedAt,
                ["decisionReason"] = row.DecisionReason,
                ["joinedAt"] = row.JoinedAt,
                ["expiresAt"] = row.ExpiresAt,
                ["paymentId"] = row.PaymentIntentId,
                ["history"] = row.History
                    .Select(entry => new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["status"] = entry.Status.ToString(),
                        ["by"] = entry.Actor.ToString(),
                        ["reason"] = entry.Reason,
                        ["at"] = entry.OccurredAt,
                    })
                    .ToList(),
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.OwnershipOffersDataSet,
        [
            .. offers.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["communityId"] = row.CommunityId.Value,
                ["community"] = names.GetValueOrDefault(row.CommunityId),
                ["youOffered"] = row.OfferedBy == member,
                ["message"] = row.Message,
                ["status"] = row.Status.ToString(),
                ["offeredAt"] = row.OfferedAt,
                ["expiresAt"] = row.ExpiresAt,
                ["respondedAt"] = row.RespondedAt,
                ["declineReason"] = row.DeclineReason,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.ClosureRequestsDataSet,
        [
            .. requests.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["communityId"] = row.CommunityId.Value,
                ["community"] = names.GetValueOrDefault(row.CommunityId),
                ["reason"] = row.Reason,
                ["status"] = row.Status.ToString(),
                ["requestedAt"] = row.RequestedAt,
                ["reviewedAt"] = row.ReviewedAt,
                ["decisionReason"] = row.DecisionReason,
                ["closedAt"] = row.ClosedAt,
            }),
        ]));
    }

    /// <summary>What they offered to do, what they did, and the work they asked others to do.</summary>
    private async Task AddVolunteeringAsync(
        List<ExportSection> sections, UserId member, CancellationToken cancellationToken)
    {
        var applications = await _dbContext.Set<VolunteerApplication>().AsNoTracking()
            .Where(row => row.VolunteerUserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var assignments = await _dbContext.Set<VolunteerAssignment>().AsNoTracking()
            .Where(row => row.VolunteerUserId == member)
            .OrderBy(row => row.StartsAt)
            .ToListAsync(cancellationToken);

        var certificates = await _dbContext.Set<VolunteerCertificate>().AsNoTracking()
            .Where(row => row.VolunteerUserId == member)
            .OrderBy(row => row.IssuedAt)
            .ToListAsync(cancellationToken);

        var workIds = applications.Select(row => row.OpportunityId)
            .Concat(assignments.Select(row => row.OpportunityId))
            .Distinct()
            .ToList();

        var opportunities = await _dbContext.Set<VolunteerOpportunity>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CreatedByUserId == member || workIds.Contains(row.Id))
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var titles = opportunities.ToDictionary(row => row.Id, row => row.Title);

        sections.Add(Section(CommunityProgrammePrivacy.VolunteerApplicationsDataSet,
        [
            .. applications.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["work"] = titles.GetValueOrDefault(row.OpportunityId),
                ["organisationId"] = row.OrganizationId,
                ["status"] = row.Status.ToString(),
                ["answers"] = row.Answers
                    .Select(answer => new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["question"] = answer.Question,
                        ["answer"] = answer.Answer,
                    })
                    .ToList(),
                ["submittedAt"] = row.SubmittedAt,
                ["decidedAt"] = row.DecidedAt,
                ["decisionReason"] = row.DecisionReason,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.VolunteerAssignmentsDataSet,
        [
            .. assignments.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["work"] = titles.GetValueOrDefault(row.OpportunityId),
                ["organisationId"] = row.OrganizationId,
                ["startsAt"] = row.StartsAt,
                ["endsAt"] = row.EndsAt,
                ["status"] = row.Status.ToString(),
                ["checkedInAt"] = row.CheckedInAt,
                ["checkedOutAt"] = row.CheckedOutAt,
                ["confirmedHours"] = row.ConfirmedHours,
                ["confirmedAt"] = row.ConfirmedAt,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.VolunteerCertificatesDataSet,
        [
            .. certificates.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["title"] = row.Title,
                ["organisationId"] = row.OrganizationId,
                ["hours"] = row.Hours,
                ["issuedAt"] = row.IssuedAt,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.OpportunitiesDataSet,
        [
            .. opportunities.Where(row => row.CreatedByUserId == member)
                .Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["opportunityId"] = row.Id.Value,
                    ["organisationId"] = row.OrganizationId,
                    ["title"] = row.Title,
                    ["description"] = row.Description,
                    ["cause"] = row.Cause,
                    ["status"] = row.Status.ToString(),
                    ["startsAt"] = row.StartsAt,
                    ["endsAt"] = row.EndsAt,
                    ["createdAt"] = row.CreatedAt,
                    ["publishedAt"] = row.PublishedAt,
                    ["deletedAt"] = row.DeletedAt,
                }),
        ]));
    }

    /// <summary>What they asked, what they answered under their name, and what they announced.</summary>
    private async Task AddPollsAndAnnouncementsAsync(
        List<ExportSection> sections, UserId member, CancellationToken cancellationToken)
    {
        var responses = await _dbContext.Set<PollResponse>().AsNoTracking()
            .Where(row => row.VoterUserId == member)
            .OrderBy(row => row.RespondedAt)
            .ToListAsync(cancellationToken);

        var answeredIds = responses.Select(row => row.PollId).Distinct().ToList();

        var polls = await _dbContext.Set<CommunityPoll>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.CreatedByUserId == member || answeredIds.Contains(row.Id))
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var byId = polls.ToDictionary(row => row.Id);

        var announcements = await _dbContext.Set<CommunityAnnouncement>().IgnoreQueryFilters().AsNoTracking()
            .Where(row => row.PublishedByUserId == member)
            .OrderBy(row => row.PublishedAt)
            .ToListAsync(cancellationToken);

        sections.Add(Section(CommunityProgrammePrivacy.PollResponsesDataSet,
        [
            .. responses.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["question"] = byId.GetValueOrDefault(row.PollId)?.Question,
                ["chosen"] = Labels(byId.GetValueOrDefault(row.PollId), row),
                ["answer"] = row.OpenResponse,
                ["respondedAt"] = row.RespondedAt,
            }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.PollsDataSet,
        [
            .. polls.Where(row => row.CreatedByUserId == member)
                .Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["pollId"] = row.Id.Value,
                    ["organisationId"] = row.OrganizationId,
                    ["question"] = row.Question,
                    ["description"] = row.Description,
                    ["options"] = row.Options.Select(option => option.Label).ToList(),
                    ["status"] = row.Status.ToString(),
                    ["isAnonymous"] = row.IsAnonymous,
                    ["opensAt"] = row.OpensAt,
                    ["closesAt"] = row.ClosesAt,
                    ["createdAt"] = row.CreatedAt,
                    ["deletedAt"] = row.DeletedAt,
                }),
        ]));

        sections.Add(Section(CommunityProgrammePrivacy.AnnouncementsDataSet,
        [
            .. announcements.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["announcementId"] = row.Id.Value,
                ["organisationId"] = row.OrganizationId,
                ["scope"] = row.Scope.ToString(),
                ["title"] = row.Title,
                ["body"] = row.Body,
                ["publishedAt"] = row.PublishedAt,
                ["deletedAt"] = row.DeletedAt,
            }),
        ]));
    }

    private static List<string> Labels(CommunityPoll? poll, PollResponse response) =>
    [
        .. response.Selections
            .Select(selection => poll?.Options.FirstOrDefault(option => option.Id == selection.OptionId)?.Label)
            .OfType<string>()
    ];

    private static ExportSection Section(
        string dataSet, IReadOnlyList<Dictionary<string, object?>> records) =>
        new(CommunityProgrammePrivacy.Module, dataSet, [.. records.Cast<IReadOnlyDictionary<string, object?>>()]);
}
