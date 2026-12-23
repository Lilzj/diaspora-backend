using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Analytics;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Reports;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Domain.Series;
using Diaspora.Modules.CommunityLife.Domain.ValueObjects;
using Diaspora.Modules.Media.Integration;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.CommunityLife.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class CommunityLifePrivacy
{
    public const string Module = CommunityLifeModuleMetadata.Name;

    public const string EventsDataSet = "events you organised";
    public const string OrganisationEventsDataSet = "events you organised for an organisation";
    public const string EventsUnderReviewDataSet = "events under review";
    public const string EventDraftsDataSet = "event drafts";
    public const string SeriesDataSet = "repeating events you organised";
    public const string OrganisationSeriesDataSet = "repeating events you organised for an organisation";
    public const string HostDetailsDataSet = "contact details, host names and addresses on your events";
    public const string ResponsesDataSet = "event responses";
    public const string MembershipsDataSet = "organisation memberships";
    public const string InvitationLinksDataSet = "invitation links to organisations";
    public const string OwnershipOffersDataSet = "offers to hand over an organisation";
    public const string OrganisationsDataSet = "organisations you created";
    public const string OrganisationsWithMembersDataSet = "organisations you own that have other members";
    public const string OrganisationsUnderReviewDataSet = "organisations under review";
    public const string OrganisationDetailsDataSet = "contact details of organisations only you ran";
    public const string AppearancesDataSet = "your entries as a speaker or leader";
    public const string ReportsDataSet = "reports you filed";
    public const string ModerationNotesDataSet = "moderation notes you wrote";
    public const string ModerationNotesWithheldDataSet = "moderation notes on your events and organisations";
    public const string ModerationStateWithheldDataSet = "report counts and moderation state of your events and organisations";
    public const string ReportDecisionsWithheldDataSet = "moderators' notes on the reports you filed";
    public const string OrganisationPagesWithheldDataSet = "pages of organisations you created and no longer run";

    /// <summary>What an attendee reads on the event page. Conversations words it the same way.</summary>
    public const string OrganiserLeftReason = "The organiser deleted their account.";

    /// <summary>What the page of an organisation nobody else ran says about its closing.</summary>
    public const string OrganisationClosedReason = "The only person running it deleted their account.";

    /// <summary>
    /// What happens to an event that is under review. It used to say "deleted when the review ends", which is only true
    /// of one that staff take down for good and nobody else answered: every other stays, as the member's events do
    /// (23 Dec 2026). What always goes is how to reach them.
    /// </summary>
    public const string EventsUnderReviewReason =
        "Under review. Your contact details on them are deleted when the review ends.";

    public const string EventsReason =
        "They stay for the people who were part of them, and show you as a deleted member. "
        + "Any still to come is cancelled, and the people coming are told.";

    public const string OrganisationEventsReason =
        "They belong to the organisation and stay with it. They show you as a deleted member.";

    public const string OrganisationsReason =
        "They stay for the people who belonged to them; one nobody else ran is closed. They show you as a deleted member.";

    public const string OrganisationsWithMembersReason =
        "Other members still belong to them, so they stay as they are until somebody else is the owner.";

    /// <summary>An organisation is closed and never deleted, whatever a review finds, so this does not say that it is.</summary>
    public const string OrganisationsUnderReviewReason =
        "Closed, and under review. Your contact details on them are deleted when the review ends.";

    public const string ReportsReason =
        "Kept word for word, for whoever is responsible for what you reported. They show you as a deleted member.";

    public const string ModerationNotesReason =
        "Notes written as staff belong to the record of what they are about, and stay with it.";

    public const string ModerationNotesWithheldReason = "Moderators' notes are the safety team's private record.";

    public const string ModerationStateWithheldReason =
        "How often something was reported, and whether it is held for review, is the safety team's record.";

    public const string OrganisationPagesWithheldReason =
        "What the page of an organisation says belongs to the people who run it now.";
}

/// <summary>
/// Erases what a member did with events and organisations — 22 Dec 2026, PR 4b.
/// <para>
/// <b>Their responses and their memberships go</b>, each through the domain first: a place they held goes
/// to the next in line, by the rule a withdrawal follows (<see cref="RsvpWithdrawalService"/>), and the
/// organisation's figures settle. A response to an event that is over is deleted as it stands, so what the
/// organiser counted at the door does not change afterwards. An offer to hand an organisation over goes
/// too, whether they made it or were asked: with one of the two gone it can never be accepted.
/// </para>
/// <para>
/// <b>So do the invitation links they made, and the one that let them in.</b> A link opens nothing once
/// whoever made it stops running the organisation, and whoever came in by one keeps the invitation.
/// </para>
/// <para>
/// <b>Events are told apart by whose they are (Q9).</b> One run for an organisation stays the
/// organisation's, contact details included: they are how the people coming reach it. The member's own
/// upcoming events are cancelled, everybody's place released and everybody told
/// (<see cref="EventCancellationService"/>); their own past ones stay for the people who were there, and
/// both lose the contact details and the host name. A draft nobody else ever saw is purged with its
/// files. Their repeating events end with their future dates.
/// </para>
/// <para>
/// <b>An organisation only they run is closed, never purged (Q10)</b>: archived, its contact details,
/// social links and pin cleared, and what it still had to come cancelled, whoever was organising it —
/// nobody is left to run it. One other members belong to is left exactly as it is. The account's deletion
/// is refused while there is one, so this is what a provider asked directly answers.
/// </para>
/// <para>
/// <b>What a moderator is holding keeps its details (Q13).</b> A hidden or removed event is still called
/// off if it was to come, and an organisation still closed, but the contact details on them may be the
/// evidence, so they stay until the review ends.
/// </para>
/// <para>
/// <b>When it has ended (23 Dec 2026, <see cref="IErasureReviews"/>)</b> they are treated like everything else the
/// member ran: the contact details go. An event that staff took down and nobody else answered goes altogether,
/// because there is nobody left for whom it would stay.
/// </para>
/// <para>
/// <b>When nobody can complain any more</b> (<see cref="IErasureContext.IsComplaintsPeriodOver"/>) the reports about
/// their own events and about an organisation nobody is left in go, with what moderators wrote about both. An event
/// that goes altogether takes the reports about it along: no later run could find them, and Trust keeps the same with
/// its case until then.
/// </para>
/// <para>
/// <b>Kept with the member's identifier</b>, which shows as a deleted member: the reports they filed, word
/// for word (Q12); the notes they wrote as staff; and what they did to other people's records — who took
/// a check-in, who decided a request, who sent an invitation — which are identifiers and nothing else.
/// </para>
/// <para>
/// A kept data set reports the same on every run, as a retained one does.
/// </para>
/// </summary>
public sealed class CommunityLifeDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IMediaAttachments _media;
    private readonly EventCancellationService _cancellations;
    private readonly RsvpWithdrawalService _withdrawals;
    private readonly IErasureReviews _reviews;
    private readonly IErasureContext _erasure;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public CommunityLifeDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        IMediaAttachments media,
        EventCancellationService cancellations,
        RsvpWithdrawalService withdrawals,
        IErasureReviews reviews,
        IErasureContext erasure,
        IGuidGenerator guids,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(cancellations);
        ArgumentNullException.ThrowIfNull(withdrawals);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(guids);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _cancellations = cancellations;
        _withdrawals = withdrawals;
        _reviews = reviews;
        _erasure = erasure;
        _guids = guids;
        _clock = clock;
    }

    public string Module => CommunityLifePrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        if (plan.ClosesAnything)
        {
            await CloseAsync(plan, cancellationToken);
        }

        foreach (var eventId in plan.ReleasedEvents)
        {
            await ReleaseAsync(eventId, cancellationToken);
        }

        if (plan.LeavesAnything)
        {
            await LeaveAsync(member, plan, cancellationToken);
        }

        if (plan.DeletesAnything)
        {
            await DeleteAsync(plan, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>
    /// The first phase: what they were running ends, and what says how to reach them goes with it. Saved
    /// before any place is released, so each cancellation says how many people it affected.
    /// </summary>
    private Task CloseAsync(Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            () =>
            {
                foreach (var organization in plan.OrganisationsArchived)
                {
                    organization.Archive(now, changedBy: null, CommunityLifePrivacy.OrganisationClosedReason);
                }

                foreach (var organization in plan.OrganisationsForgotten)
                {
                    organization.ForgetContact();
                }

                // The series before their dates: a date's cancellation says whether the whole series went.
                foreach (var series in plan.SeriesCancelled)
                {
                    series.Cancel(now, cancelledBy: null, CommunityLifePrivacy.OrganiserLeftReason);
                }

                foreach (var series in plan.SeriesForgotten)
                {
                    series.ForgetHost();
                }

                foreach (var communityEvent in plan.EventsForgotten)
                {
                    communityEvent.ForgetHost();
                }

                var cancelledSeries = plan.SeriesCancelled.ToDictionary(series => series.Id);

                foreach (var communityEvent in plan.EventsCancelled)
                {
                    _cancellations.Cancel(
                        communityEvent,
                        cancelledBy: null,
                        CommunityLifePrivacy.OrganiserLeftReason,
                        now,
                        communityEvent.SeriesId is { } series ? cancelledSeries.GetValueOrDefault(series) : null);
                }

                return Task.CompletedTask;
            },
            cancellationToken);
    }

    /// <summary>
    /// The second phase, for one cancelled event: every place is released, a page at a time, each saved
    /// before the next is read.
    /// </summary>
    private async Task ReleaseAsync(CommunityEventId eventId, CancellationToken cancellationToken)
    {
        int released;

        do
        {
            released = 0;

            await _dbContext.SaveStagedAsync(
                async () => released = await _cancellations.ReleaseNextAsync(eventId, _clock.UtcNow, cancellationToken),
                cancellationToken);
        }
        while (released > 0);
    }

    /// <summary>
    /// The third phase: the member leaves what other people run, while their rows are still there to be
    /// counted out — the events they said they would come to, the organisations they belong to, the bills
    /// and pages that name them.
    /// </summary>
    private Task LeaveAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var response in plan.ResponsesWithdrawn)
                {
                    await _withdrawals.WithdrawAsync(response, reason: null, now, cancellationToken);
                }

                foreach (var membership in plan.MembershipsEnded)
                {
                    // An owner cannot leave. A second one steps down first and leaves the first to carry
                    // on; the only one has just closed the organisation.
                    if (membership.Role == MembershipRole.Owner)
                    {
                        membership.ChangeRole(MembershipRole.Member, now, changedBy: null);
                    }

                    membership.Leave(_guids.NewSequentialGuid(), now);
                }

                foreach (var communityEvent in plan.EventsNamingThem)
                {
                    communityEvent.ForgetMember(member);
                }

                foreach (var organization in plan.OrganisationsNamingThem)
                {
                    organization.ForgetMember(member);
                }
            },
            cancellationToken);
    }

    /// <summary>The last phase: files first, then what goes for good.</summary>
    private Task DeleteAsync(Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var draft in plan.EventsPurged)
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.Event, draft.Id.Value, cancellationToken);
                }

                _dbContext.Set<EventRsvp>().RemoveRange(plan.Responses);
                _dbContext.Set<OrganizationMembership>().RemoveRange(plan.Memberships);
                _dbContext.Set<OrganizationInvitationLink>().RemoveRange(plan.InvitationLinks);
                _dbContext.Set<OrganizationOwnershipOffer>().RemoveRange(plan.OwnershipOffers);
                _dbContext.Set<EventAnalytics>().RemoveRange(plan.AnalyticsOfPurged);
                _dbContext.Set<CommunityLifeReport>().RemoveRange(plan.ReportsOfPurged);

                if (plan.Safety is { } safety)
                {
                    _dbContext.Set<CommunityLifeReport>().RemoveRange(safety.Reports);
                    _dbContext.RemoveRange(safety.EventNotes);
                    _dbContext.RemoveRange(safety.OrganisationNotes);
                }

                // The removal event first, which stops a reminder armed for the date, then the real
                // delete; the programme, speakers and references go by cascade.
                foreach (var draft in plan.EventsPurged.Where(draft => !draft.IsDeleted))
                {
                    draft.MarkDeleted(now, userId: null);
                }

                _purge.PurgeRange(plan.EventsPurged);
                _purge.PurgeRange(plan.SeriesPurged);
            },
            cancellationToken);
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var memberships = await Read(_dbContext.Set<OrganizationMembership>()
                .Where(membership => membership.MemberUserId == member), tracking)
            .ToListAsync(cancellationToken);

        var run = await OrganisationsOnlyTheyRunAsync(member, memberships, tracking, cancellationToken);
        var held = run.UnderReview.Concat(run.WithMembers).Select(organization => organization.Id).ToHashSet();

        // Nobody is left to run what these still had to come.
        var closing = run.Closed.Concat(run.UnderReview).Select(organization => organization.Id).ToList();

        var events = await EventsAsync(member, closing, tracking, cancellationToken);
        var series = await SeriesAsync(member, closing, events, tracking, cancellationToken);

        var responses = await Read(_dbContext.Set<EventRsvp>()
                .Where(response => response.AttendeeUserId == member), tracking)
            .ToListAsync(cancellationToken);

        var created = await _dbContext.Set<Organization>().IgnoreQueryFilters().AsNoTracking()
            .Where(organization => organization.CreatedByUserId == member)
            .Select(organization => organization.Id)
            .ToListAsync(cancellationToken);

        var purged = events.Purged.Select(communityEvent => communityEvent.Id).ToHashSet();
        var purgedIds = purged.Select(id => id.Value).ToList();
        var memberId = member.Value;

        // Their name on somebody else's bill, or on a page. Not on what is going anyway.
        var naming = (await Read(_dbContext.Set<CommunityEvent>().IgnoreQueryFilters()
                    .Where(communityEvent => communityEvent.Speakers.Any(speaker => speaker.MemberUserId == memberId)), tracking)
                .ToListAsync(cancellationToken))
            .Where(communityEvent => !purged.Contains(communityEvent.Id))
            .ToList();

        var leading = await Read(_dbContext.Set<Organization>().IgnoreQueryFilters()
                .Where(organization => organization.Leaders.Any(leader => leader.MemberUserId == memberId)), tracking)
            .ToListAsync(cancellationToken);

        return new Plan
        {
            Safety = _erasure.IsComplaintsPeriodOver(member.Value)
                ? await SafetyRecordsAsync(
                    member,
                    events,
                    created.Union(run.Closed.Select(organization => organization.Id))
                        .Where(id => !held.Contains(id))
                        .ToList(),
                    tracking,
                    cancellationToken)
                : null,
            Events = events,
            Series = series,
            Responses = responses,
            ResponsesWithdrawn = await ToWithdrawAsync(responses, events, cancellationToken),
            Memberships = memberships.Where(membership => !held.Contains(membership.OrganizationId)).ToList(),
            InvitationLinks = await Read(_dbContext.Set<OrganizationInvitationLink>()
                    .Where(link => link.CreatedByUserId == member || link.UsedByUserId == member), tracking)
                .ToListAsync(cancellationToken),
            OwnershipOffers = await Read(_dbContext.Set<OrganizationOwnershipOffer>()
                    .Where(offer => offer.OfferedBy == member || offer.OfferedTo == member), tracking)
                .ToListAsync(cancellationToken),
            OrganisationsCreated = created.Count(id => !held.Contains(id)),
            OrganisationsWithMembers = run.WithMembers.Count,
            OrganisationsUnderReview = run.UnderReview.Count,
            OrganisationsArchived = run.Closed.Concat(run.UnderReview)
                .Where(organization => !organization.IsDeleted && organization.Status != OrganizationStatus.Archived)
                .ToList(),
            OrganisationsForgotten = run.Closed.Where(organization => organization.HoldsContact).ToList(),
            EventsNamingThem = naming,
            OrganisationsNamingThem = leading,
            Appearances =
                naming.Sum(communityEvent => communityEvent.Speakers.Count(speaker => speaker.MemberUserId == memberId))
                + leading.Sum(organization => organization.Leaders.Count(leader => leader.MemberUserId == memberId)),
            AnalyticsOfPurged = purged.Count == 0
                ? []
                : await Read(_dbContext.Set<EventAnalytics>()
                        .Where(row => purged.Contains(row.EventId)), tracking)
                    .ToListAsync(cancellationToken),
            ReportsOfPurged = purged.Count == 0
                ? []
                : await Read(_dbContext.Set<CommunityLifeReport>().IgnoreQueryFilters()
                        .Where(report => report.SubjectType == ReportSubjectType.Event
                                         && purgedIds.Contains(report.SubjectId)), tracking)
                    .ToListAsync(cancellationToken),
            ReportsFiled = await _dbContext.Set<CommunityLifeReport>().AsNoTracking()
                .CountAsync(report => report.ReportedByUserId == member, cancellationToken),
            ModerationNotes = await NotesWrittenAsync(member, purged, cancellationToken)
        };
    }

    /// <summary>
    /// What other people reported about what the member ran, and what moderators wrote about it. An organisation that
    /// somebody still belongs to is that person's to run, and so is what was said about it.
    /// </summary>
    private async Task<SafetyRecords> SafetyRecordsAsync(
        UserId member,
        EventPlan events,
        List<OrganizationId> organisations,
        bool tracking,
        CancellationToken cancellationToken)
    {
        var carriedOn = organisations.Count == 0
            ? []
            : (await _dbContext.Set<OrganizationMembership>().AsNoTracking()
                    .Where(membership => organisations.Contains(membership.OrganizationId)
                                         && membership.MemberUserId != member
                                         && membership.Status == MembershipStatus.Active)
                    .Select(membership => membership.OrganizationId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();

        var leftIds = organisations.Where(id => !carriedOn.Contains(id)).ToList();
        var left = leftIds.Count == 0
            ? []
            : await Read(_dbContext.Set<Organization>().IgnoreQueryFilters()
                    .Where(organization => leftIds.Contains(organization.Id)), tracking)
                .ToListAsync(cancellationToken);

        var theirs = events.Own.Where(communityEvent => !events.Waiting.Contains(communityEvent.Id.Value)).ToList();
        var eventIds = theirs.Select(communityEvent => communityEvent.Id.Value).ToList();
        var organisationIds = leftIds.Select(id => id.Value).ToList();

        var reports = eventIds.Count + organisationIds.Count == 0
            ? []
            : await Read(_dbContext.Set<CommunityLifeReport>().IgnoreQueryFilters()
                    .Where(report =>
                        (report.SubjectType == ReportSubjectType.Event && eventIds.Contains(report.SubjectId))
                        || (report.SubjectType == ReportSubjectType.Organization
                            && organisationIds.Contains(report.SubjectId))), tracking)
                .ToListAsync(cancellationToken);

        return new SafetyRecords(
            reports,
            theirs.SelectMany(communityEvent => communityEvent.ModerationNotes).ToList(),
            left.SelectMany(organization => organization.ModerationNotes).ToList());
    }

    /// <summary>
    /// The organisations nobody else owns, by what becomes of each. By membership rather than through
    /// <c>SoleOwnership</c>, which answers the blocker's question and so leaves out the archived and the
    /// deleted: those still hold the member's phone number.
    /// </summary>
    private async Task<(List<Organization> Closed, List<Organization> UnderReview, List<Organization> WithMembers)>
        OrganisationsOnlyTheyRunAsync(
            UserId member,
            List<OrganizationMembership> memberships,
            bool tracking,
            CancellationToken cancellationToken)
    {
        var owned = memberships
            .Where(membership => membership is { IsCurrent: true, Role: MembershipRole.Owner })
            .Select(membership => membership.OrganizationId)
            .ToList();

        if (owned.Count == 0)
        {
            return ([], [], []);
        }

        var others = await _dbContext.Set<OrganizationMembership>().AsNoTracking()
            .Where(membership => owned.Contains(membership.OrganizationId)
                                 && membership.MemberUserId != member
                                 && membership.Status == MembershipStatus.Active)
            .Select(membership => new { membership.OrganizationId, membership.Role })
            .ToListAsync(cancellationToken);

        var carriedOn = others
            .Where(other => other.Role == MembershipRole.Owner)
            .Select(other => other.OrganizationId)
            .ToHashSet();

        var withMembers = others.Select(other => other.OrganizationId).ToHashSet();
        var alone = owned.Where(id => !carriedOn.Contains(id)).ToList();

        var organizations = await Read(_dbContext.Set<Organization>().IgnoreQueryFilters()
                .Where(organization => alone.Contains(organization.Id)), tracking)
            .ToListAsync(cancellationToken);

        // One already archived or deleted has nothing left for anybody to run, whoever belonged to it.
        var kept = organizations
            .Where(organization => withMembers.Contains(organization.Id)
                                   && !organization.IsDeleted
                                   && organization.Status != OrganizationStatus.Archived)
            .ToList();

        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Organization,
            organizations.Except(kept)
                .Where(organization => IsHeldBack(organization.ModerationState))
                .Select(organization => organization.Id.Value)
                .ToList(),
            cancellationToken);

        var underReview = organizations.Except(kept)
            .Where(organization => waiting.Contains(organization.Id.Value))
            .ToList();

        return (organizations.Except(kept).Except(underReview).ToList(), underReview, kept);
    }

    /// <summary>
    /// Their events, and what is still to come of an organisation that is closing, whoever organises it.
    /// </summary>
    private async Task<EventPlan> EventsAsync(
        UserId member, List<OrganizationId> closing, bool tracking, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        var theirs = await Read(_dbContext.Set<CommunityEvent>().IgnoreQueryFilters()
                .Where(communityEvent => communityEvent.OrganizerUserId == member), tracking)
            .ToListAsync(cancellationToken);

        var othersInClosing = closing.Count == 0
            ? []
            : await Read(_dbContext.Set<CommunityEvent>()
                    .Where(communityEvent => communityEvent.OrganizerUserId != member
                                             && communityEvent.OrganizationId != null
                                             && closing.Contains(communityEvent.OrganizationId)
                                             && (communityEvent.Status == EventStatus.Published
                                                 || communityEvent.Status == EventStatus.InProgress
                                                 || communityEvent.Status == EventStatus.Cancelled)), tracking)
                .ToListAsync(cancellationToken);

        var elsewhere = theirs
            .Where(communityEvent => communityEvent.OrganizationId is { } organization && !closing.Contains(organization))
            .Select(communityEvent => communityEvent.OrganizationId!)
            .Distinct()
            .ToList();

        var stillRun = elsewhere.Count == 0
            ? []
            : (await _dbContext.Set<OrganizationMembership>().AsNoTracking()
                    .Where(membership => elsewhere.Contains(membership.OrganizationId)
                                         && membership.Status == MembershipStatus.Active)
                    .Select(membership => membership.OrganizationId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();

        // Theirs to end: run for nobody, or for an organisation that is closing with them. Or for one that nobody is
        // left in, which is what a later run finds of one this erasure closed: their own membership went with it, and
        // an event a moderator was still looking at would otherwise keep their phone number for ever.
        var own = theirs
            .Where(communityEvent => communityEvent.OrganizationId is not { } organization
                                     || closing.Contains(organization)
                                     || !stillRun.Contains(organization))
            .ToList();

        var ownIds = own.Select(communityEvent => communityEvent.Id).ToList();

        var answeredByOthers = ownIds.Count == 0
            ? []
            : (await _dbContext.Set<EventRsvp>().AsNoTracking()
                    .Where(response => ownIds.Contains(response.EventId) && response.AttendeeUserId != member)
                    .Select(response => response.EventId)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                .ToHashSet();

        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Event,
            own.Where(communityEvent => IsHeldBack(communityEvent.ModerationState))
                .Select(communityEvent => communityEvent.Id.Value)
                .ToList(),
            cancellationToken);

        // Nobody else ever saw it, or they deleted it, or staff took it down for good; and nobody's answer
        // hangs off it. One that a moderator still has to decide about is none of these.
        var purged = own
            .Where(communityEvent => (communityEvent.FirstPublishedAt is null
                                      || communityEvent.IsDeleted
                                      || IsHeldBack(communityEvent.ModerationState))
                                     && !answeredByOthers.Contains(communityEvent.Id)
                                     && !waiting.Contains(communityEvent.Id.Value))
            .ToList();

        var kept = own.Except(purged).ToList();

        var cancelled = kept.Concat(othersInClosing)
            .Where(communityEvent => !communityEvent.IsDeleted
                                     && EventStatusTransitions.CanTransition(communityEvent.Status, EventStatus.Cancelled)
                                     && !communityEvent.Schedule.HasEnded(now))
            .ToList();

        // Called off by this run, or by an earlier one that stopped before everybody was released.
        var alreadyOff = kept.Concat(othersInClosing)
            .Where(communityEvent => communityEvent.Status == EventStatus.Cancelled)
            .Select(communityEvent => communityEvent.Id)
            .ToList();

        var releasable = RsvpStatusTransitions.Releasable;

        var stillHolding = alreadyOff.Count == 0
            ? []
            : await _dbContext.Set<EventRsvp>().AsNoTracking()
                .Where(response => alreadyOff.Contains(response.EventId) && releasable.Contains(response.Status))
                .Select(response => response.EventId)
                .Distinct()
                .ToListAsync(cancellationToken);

        return new EventPlan(
            theirs.Except(purged).ToList(),
            kept,
            purged,
            cancelled,
            cancelled.Select(communityEvent => communityEvent.Id).Concat(stillHolding).ToList(),
            kept.Where(communityEvent => !waiting.Contains(communityEvent.Id.Value) && communityEvent.HoldsHost)
                .ToList(),
            waiting);
    }

    private async Task<SeriesPlan> SeriesAsync(
        UserId member,
        List<OrganizationId> closing,
        EventPlan events,
        bool tracking,
        CancellationToken cancellationToken)
    {
        var theirs = await Read(_dbContext.Set<EventSeries>().IgnoreQueryFilters()
                .Where(series => series.OrganizerUserId == member), tracking)
            .ToListAsync(cancellationToken);

        // Somebody else's series in a closing organisation would go on writing dates for it.
        var othersInClosing = closing.Count == 0
            ? []
            : await Read(_dbContext.Set<EventSeries>()
                    .Where(series => series.OrganizerUserId != member
                                     && series.OrganizationId != null
                                     && closing.Contains(series.OrganizationId)), tracking)
                .ToListAsync(cancellationToken);

        var own = theirs
            .Where(series => series.OrganizationId is not { } organization || closing.Contains(organization))
            .ToList();

        // A series goes with its last date: never announced, or deleted, and none of its dates stays.
        var withDates = events.Kept
            .Where(communityEvent => communityEvent.SeriesId is not null)
            .Select(communityEvent => communityEvent.SeriesId!)
            .ToHashSet();

        var purged = own
            .Where(series => (series.FirstPublishedAt is null || series.IsDeleted) && !withDates.Contains(series.Id))
            .ToList();

        var kept = own.Except(purged).ToList();

        return new SeriesPlan(
            theirs.Except(purged).ToList(),
            purged,
            kept.Concat(othersInClosing)
                .Where(series => !series.IsDeleted
                                 && EventSeriesStatusTransitions.CanTransition(series.Status, EventSeriesStatus.Cancelled))
                .ToList(),
            kept.Where(series => series.HoldsHost).ToList());
    }

    /// <summary>
    /// The responses that still hold somebody's place, or a turn in the queue for one: live, to an event
    /// that is still to come and that this erasure is not calling off itself.
    /// </summary>
    private async Task<List<EventRsvp>> ToWithdrawAsync(
        List<EventRsvp> responses, EventPlan events, CancellationToken cancellationToken)
    {
        var live = responses
            .Where(response => RsvpStatusTransitions.CanTransition(response.Status, RsvpStatus.Cancelled)
                               && !events.Released.Contains(response.EventId))
            .ToList();

        var ids = live.Select(response => response.EventId).ToList();

        if (ids.Count == 0)
        {
            return [];
        }

        var now = _clock.UtcNow;

        var toCome = (await _dbContext.Set<CommunityEvent>().AsNoTracking()
                .Where(communityEvent => ids.Contains(communityEvent.Id)
                                         && communityEvent.Schedule.EndsAt > now
                                         && (communityEvent.Status == EventStatus.Published
                                             || communityEvent.Status == EventStatus.InProgress))
                .Select(communityEvent => communityEvent.Id)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        return live.Where(response => toCome.Contains(response.EventId)).ToList();
    }

    /// <summary>Notes the member wrote as staff on events and organisations that stay.</summary>
    private async Task<int> NotesWrittenAsync(
        UserId member, HashSet<CommunityEventId> purged, CancellationToken cancellationToken)
    {
        var onEvents = (await _dbContext.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
                .Where(communityEvent => communityEvent.ModerationNotes.Any(note => note.AuthorId == member))
                .ToListAsync(cancellationToken))
            .Where(communityEvent => !purged.Contains(communityEvent.Id))
            .Sum(communityEvent => communityEvent.ModerationNotes.Count(note => note.AuthorId == member));

        var onOrganizations = (await _dbContext.Set<Organization>().IgnoreQueryFilters().AsNoTracking()
                .Where(organization => organization.ModerationNotes.Any(note => note.AuthorId == member))
                .ToListAsync(cancellationToken))
            .Sum(organization => organization.ModerationNotes.Count(note => note.AuthorId == member));

        return onEvents + onOrganizations;
    }

    /// <summary>
    /// A moderator took it off the site: to look at it, or for good. The state is the same for both, so whether anybody
    /// still has to decide is asked of <see cref="IErasureReviews"/>.
    /// </summary>
    private static bool IsHeldBack(CommunityLifeModerationState state) =>
        state is CommunityLifeModerationState.Hidden or CommunityLifeModerationState.Suspended;

    private static IQueryable<T> Read<T>(IQueryable<T> query, bool tracking)
        where T : class =>
        tracking ? query : query.AsNoTracking();

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<ErasureResult> Results(Plan plan)
    {
        var underReview = plan.Events.Kept.Count(communityEvent => plan.Events.Waiting.Contains(communityEvent.Id.Value));
        var others = plan.Events.Kept
            .Where(communityEvent => !plan.Events.Waiting.Contains(communityEvent.Id.Value))
            .ToList();

        // By the organisation the event was made for, not by whether it is closing: a later run finds the
        // organisation closed already, and has to report the same.
        var own = others.Count(communityEvent => communityEvent.OrganizationId is null);

        return
        [
            Retained(CommunityLifePrivacy.EventsDataSet, own, CommunityLifePrivacy.EventsReason),
            Retained(
                CommunityLifePrivacy.OrganisationEventsDataSet,
                others.Count - own,
                CommunityLifePrivacy.OrganisationEventsReason),
            KeptUntil.ReviewEnds(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.EventsUnderReviewDataSet,
                underReview,
                CommunityLifePrivacy.EventsUnderReviewReason),
            Deleted(CommunityLifePrivacy.EventDraftsDataSet, plan.Events.Purged.Count + plan.Series.Purged.Count),
            Retained(
                CommunityLifePrivacy.SeriesDataSet,
                plan.Series.Kept.Count(series => series.OrganizationId is null),
                CommunityLifePrivacy.EventsReason),
            Retained(
                CommunityLifePrivacy.OrganisationSeriesDataSet,
                plan.Series.Kept.Count(series => series.OrganizationId is not null),
                CommunityLifePrivacy.OrganisationEventsReason),
            Anonymized(CommunityLifePrivacy.HostDetailsDataSet, plan.Events.Forgotten.Count + plan.Series.Forgotten.Count),
            Deleted(CommunityLifePrivacy.ResponsesDataSet, plan.Responses.Count),
            Deleted(CommunityLifePrivacy.MembershipsDataSet, plan.Memberships.Count),
            Deleted(CommunityLifePrivacy.InvitationLinksDataSet, plan.InvitationLinks.Count),
            Deleted(CommunityLifePrivacy.OwnershipOffersDataSet, plan.OwnershipOffers.Count),
            Retained(
                CommunityLifePrivacy.OrganisationsDataSet, plan.OrganisationsCreated, CommunityLifePrivacy.OrganisationsReason),
            Retained(
                CommunityLifePrivacy.OrganisationsWithMembersDataSet,
                plan.OrganisationsWithMembers,
                CommunityLifePrivacy.OrganisationsWithMembersReason),
            KeptUntil.ReviewEnds(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.OrganisationsUnderReviewDataSet,
                plan.OrganisationsUnderReview,
                CommunityLifePrivacy.OrganisationsUnderReviewReason),
            Anonymized(CommunityLifePrivacy.OrganisationDetailsDataSet, plan.OrganisationsForgotten.Count),
            Deleted(CommunityLifePrivacy.AppearancesDataSet, plan.Appearances),
            Retained(CommunityLifePrivacy.ReportsDataSet, plan.ReportsFiled, CommunityLifePrivacy.ReportsReason),
            Retained(
                CommunityLifePrivacy.ModerationNotesDataSet, plan.ModerationNotes, CommunityLifePrivacy.ModerationNotesReason),
            .. KeptUntil.SafetyRecordsThatGo(CommunityLifePrivacy.Module, plan.Safety?.Count),
        ];
    }

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(CommunityLifePrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(CommunityLifePrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept under the member's identifier, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(CommunityLifePrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(CommunityLifePrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    // ── What one erasure of this member will do, read once ───────────────────────────────────

    /// <param name="Kept">Every event they organised that stays, whoever it was for.</param>
    /// <param name="Own">Those of them that nobody else runs.</param>
    /// <param name="Purged">Drafts nobody else saw, and events that were deleted or taken down and nobody answered.</param>
    /// <param name="Cancelled">Still to come, with nobody left to run it.</param>
    /// <param name="Released">The cancelled events whose places have to be given back.</param>
    /// <param name="Forgotten">Their own that stay, with contact details or a host name to clear.</param>
    /// <param name="Waiting">Their own that a moderator still has to decide about.</param>
    private sealed record EventPlan(
        List<CommunityEvent> Kept,
        List<CommunityEvent> Own,
        List<CommunityEvent> Purged,
        List<CommunityEvent> Cancelled,
        List<CommunityEventId> Released,
        List<CommunityEvent> Forgotten,
        IReadOnlySet<Guid> Waiting);

    /// <summary>The same for the repeating ones, whose dates are events in their own right.</summary>
    private sealed record SeriesPlan(
        List<EventSeries> Kept,
        List<EventSeries> Purged,
        List<EventSeries> Cancelled,
        List<EventSeries> Forgotten);

    /// <summary>What goes when nobody can complain any more.</summary>
    private sealed record SafetyRecords(
        List<CommunityLifeReport> Reports,
        List<EventModerationNote> EventNotes,
        List<OrganizationModerationNote> OrganisationNotes)
    {
        public int Count => Reports.Count + EventNotes.Count + OrganisationNotes.Count;
    }

    private sealed class Plan
    {
        /// <summary>Null while a complaint may still need it.</summary>
        public required SafetyRecords? Safety { get; init; }

        public required EventPlan Events { get; init; }

        public required SeriesPlan Series { get; init; }

        public required List<EventRsvp> Responses { get; init; }

        public required List<EventRsvp> ResponsesWithdrawn { get; init; }

        public required List<OrganizationMembership> Memberships { get; init; }

        public required List<OrganizationInvitationLink> InvitationLinks { get; init; }

        public required List<OrganizationOwnershipOffer> OwnershipOffers { get; init; }

        public required int OrganisationsCreated { get; init; }

        public required int OrganisationsWithMembers { get; init; }

        public required int OrganisationsUnderReview { get; init; }

        public required List<Organization> OrganisationsArchived { get; init; }

        public required List<Organization> OrganisationsForgotten { get; init; }

        public required List<CommunityEvent> EventsNamingThem { get; init; }

        public required List<Organization> OrganisationsNamingThem { get; init; }

        public required int Appearances { get; init; }

        public required List<EventAnalytics> AnalyticsOfPurged { get; init; }

        /// <summary>What was reported about the events that go altogether, and is found through them.</summary>
        public required List<CommunityLifeReport> ReportsOfPurged { get; init; }

        public required int ReportsFiled { get; init; }

        public required int ModerationNotes { get; init; }

        public List<CommunityEvent> EventsPurged => Events.Purged;

        public List<CommunityEvent> EventsCancelled => Events.Cancelled;

        public List<CommunityEvent> EventsForgotten => Events.Forgotten;

        public List<CommunityEventId> ReleasedEvents => Events.Released;

        public List<EventSeries> SeriesPurged => Series.Purged;

        public List<EventSeries> SeriesCancelled => Series.Cancelled;

        public List<EventSeries> SeriesForgotten => Series.Forgotten;

        /// <summary>The memberships still open, asked for or offered: the ones an organisation counts.</summary>
        public IEnumerable<OrganizationMembership> MembershipsEnded =>
            Memberships.Where(membership => membership.IsCurrent || membership.IsPending);

        public bool ClosesAnything =>
            EventsCancelled.Count + EventsForgotten.Count + SeriesCancelled.Count + SeriesForgotten.Count
            + OrganisationsArchived.Count + OrganisationsForgotten.Count > 0;

        public bool LeavesAnything =>
            ResponsesWithdrawn.Count + EventsNamingThem.Count + OrganisationsNamingThem.Count > 0
            || MembershipsEnded.Any();

        public bool DeletesAnything =>
            Responses.Count + Memberships.Count + InvitationLinks.Count + OwnershipOffers.Count
            + EventsPurged.Count + SeriesPurged.Count + (Safety?.Count ?? 0) > 0;
    }
}

/// <summary>
/// Gives a member back what they did with events and organisations — 22 Dec 2026, PR 4b.
/// <para>
/// Every event and repeating event they organised, with its times, place, contact details and figures,
/// deleted ones included and saying so; every response they made, with its history; every organisation
/// they belong to or belonged to, with theirs; the offers they made or were made to hand one over; the
/// organisations they created; each bill or page that names them; the invitation links they made; the
/// reports they filed, with the outcome.
/// </para>
/// <para>
/// <b>Nobody else is in it.</b> Who took a check-in, decided a request or opened an invitation link is another
/// member, and is left out; a history entry carries its reason only where the member wrote it.
/// </para>
/// <para>
/// <b>Withheld, with the reason, every time</b> (owner's decision 7): moderators' notes, the report counts
/// and moderation state, and the notes on how their reports were decided.
/// </para>
/// <para>
/// <b>So is the page of an organisation they created and no longer run.</b> Whoever runs it now wrote
/// what it says, contact details included, and it may be private. Until 22 Dec 2026 it was in here,
/// however long ago its creator had handed it on.
/// </para>
/// </summary>
public sealed class CommunityLifeDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public CommunityLifeDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        _dbContext = dbContext;
    }

    public string Module => CommunityLifePrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var events = await _dbContext.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
            .Where(communityEvent => communityEvent.OrganizerUserId == member)
            .OrderBy(communityEvent => communityEvent.CreatedAt)
            .ToListAsync(cancellationToken);

        var series = await _dbContext.Set<EventSeries>().IgnoreQueryFilters().AsNoTracking()
            .Where(candidate => candidate.OrganizerUserId == member)
            .OrderBy(candidate => candidate.CreatedAt)
            .ToListAsync(cancellationToken);

        var responses = await _dbContext.Set<EventRsvp>().AsNoTracking()
            .Where(response => response.AttendeeUserId == member)
            .OrderBy(response => response.CreatedAt)
            .ToListAsync(cancellationToken);

        var memberships = await _dbContext.Set<OrganizationMembership>().AsNoTracking()
            .Where(membership => membership.MemberUserId == member)
            .OrderBy(membership => membership.CreatedAt)
            .ToListAsync(cancellationToken);

        var offers = await _dbContext.Set<OrganizationOwnershipOffer>().AsNoTracking()
            .Where(offer => offer.OfferedBy == member || offer.OfferedTo == member)
            .OrderBy(offer => offer.OfferedAt)
            .ToListAsync(cancellationToken);

        var created = await _dbContext.Set<Organization>().IgnoreQueryFilters().AsNoTracking()
            .Where(organization => organization.CreatedByUserId == member)
            .OrderBy(organization => organization.CreatedAt)
            .ToListAsync(cancellationToken);

        // The rule of CommunityLifeAuthorizationService.AdministersAsync: their membership decides, and
        // a creator with no record there at all still runs it.
        var noLongerRun = memberships
            .Where(membership => !membership.CanAdminister)
            .Select(membership => membership.OrganizationId)
            .ToHashSet();

        var reports = await _dbContext.Set<CommunityLifeReport>().AsNoTracking()
            .Where(report => report.ReportedByUserId == member)
            .OrderBy(report => report.CreatedAt)
            .ToListAsync(cancellationToken);

        var titles = await EventTitlesAsync(responses, cancellationToken);
        var names = await OrganisationNamesAsync(
            [
                .. memberships.Select(membership => membership.OrganizationId),
                .. offers.Select(offer => offer.OrganizationId)
            ],
            cancellationToken);

        var links = await _dbContext.Set<OrganizationInvitationLink>().AsNoTracking()
            .Where(link => link.CreatedByUserId == member)
            .OrderBy(link => link.CreatedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(CommunityLifePrivacy.EventsDataSet, events.Select(EventRecord)),
            Section(CommunityLifePrivacy.SeriesDataSet, series.Select(SeriesRecord)),
            Section(CommunityLifePrivacy.ResponsesDataSet, responses.Select(response => ResponseRecord(response, titles))),
            Section(
                CommunityLifePrivacy.MembershipsDataSet,
                memberships.Select(membership => MembershipRecord(membership, names))),
            Section(
                CommunityLifePrivacy.OwnershipOffersDataSet,
                offers.Select(offer => OwnershipOfferRecord(offer, member, names))),
            Section(
                CommunityLifePrivacy.OrganisationsDataSet,
                created.Select(organization => noLongerRun.Contains(organization.Id)
                    ? CreationRecord(organization)
                    : OrganisationRecord(organization))),
            Section(CommunityLifePrivacy.AppearancesDataSet, await AppearancesAsync(userId, cancellationToken)),
            Section(
                CommunityLifePrivacy.InvitationLinksDataSet,
                links.Select(link => InvitationLinkRecord(link, names))),
            Section(CommunityLifePrivacy.ReportsDataSet, reports.Select(ReportRecord)),
            ExportSection.Withheld(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.ModerationNotesWithheldDataSet,
                CommunityLifePrivacy.ModerationNotesWithheldReason),
            ExportSection.Withheld(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.ModerationStateWithheldDataSet,
                CommunityLifePrivacy.ModerationStateWithheldReason),
            ExportSection.Withheld(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.ReportDecisionsWithheldDataSet,
                CommunityLifePrivacy.ModerationNotesWithheldReason),
            ExportSection.Withheld(
                CommunityLifePrivacy.Module,
                CommunityLifePrivacy.OrganisationPagesWithheldDataSet,
                CommunityLifePrivacy.OrganisationPagesWithheldReason),
        ];
    }

    private async Task<Dictionary<CommunityEventId, string>> EventTitlesAsync(
        List<EventRsvp> responses, CancellationToken cancellationToken)
    {
        var ids = responses.Select(response => response.EventId).Distinct().ToList();

        return ids.Count == 0
            ? []
            : await _dbContext.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
                .Where(communityEvent => ids.Contains(communityEvent.Id))
                .Select(communityEvent => new { communityEvent.Id, Title = communityEvent.Title.Value })
                .ToDictionaryAsync(row => row.Id, row => row.Title, cancellationToken);
    }

    private async Task<Dictionary<OrganizationId, string>> OrganisationNamesAsync(
        IEnumerable<OrganizationId> organisations, CancellationToken cancellationToken)
    {
        var ids = organisations.Distinct().ToList();

        return ids.Count == 0
            ? []
            : await _dbContext.Set<Organization>().IgnoreQueryFilters().AsNoTracking()
                .Where(organization => ids.Contains(organization.Id))
                .Select(organization => new { organization.Id, Name = organization.Name.Value })
                .ToDictionaryAsync(row => row.Id, row => row.Name, cancellationToken);
    }

    /// <summary>What a bill or a page says about them, in the words of whoever wrote it.</summary>
    private async Task<IReadOnlyList<Dictionary<string, object?>>> AppearancesAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        var events = await _dbContext.Set<CommunityEvent>().IgnoreQueryFilters().AsNoTracking()
            .Where(communityEvent => communityEvent.Speakers.Any(speaker => speaker.MemberUserId == userId))
            .ToListAsync(cancellationToken);

        var organizations = await _dbContext.Set<Organization>().IgnoreQueryFilters().AsNoTracking()
            .Where(organization => organization.Leaders.Any(leader => leader.MemberUserId == userId))
            .ToListAsync(cancellationToken);

        return
        [
            .. events.SelectMany(communityEvent => communityEvent.Speakers
                .Where(speaker => speaker.MemberUserId == userId)
                .Select(speaker => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["as"] = "speaker",
                    ["event"] = communityEvent.Title.Value,
                    ["name"] = speaker.Name,
                    ["title"] = speaker.Title,
                    ["organisation"] = speaker.Organization,
                    ["biography"] = speaker.Biography,
                    ["photoMediaId"] = speaker.PhotoMediaId
                })),
            .. organizations.SelectMany(organization => organization.Leaders
                .Where(leader => leader.MemberUserId == userId)
                .Select(leader => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["as"] = "leader",
                    ["organisation"] = organization.Name.Value,
                    ["name"] = leader.Name,
                    ["title"] = leader.Role,
                    ["photoMediaId"] = leader.PhotoMediaId
                }))
        ];
    }

    private static Dictionary<string, object?> EventRecord(CommunityEvent communityEvent) =>
        new(StringComparer.Ordinal)
        {
            ["eventId"] = communityEvent.Id.Value,
            ["organisationId"] = communityEvent.OrganizationId?.Value,
            ["title"] = communityEvent.Title.Value,
            ["summary"] = communityEvent.Description.Summary,
            ["description"] = communityEvent.Description.Body,
            ["category"] = communityEvent.CategoryKey,
            ["status"] = communityEvent.Status.ToString(),
            ["visibility"] = communityEvent.Visibility.ToString(),
            ["startsAt"] = communityEvent.Schedule.StartsAt,
            ["endsAt"] = communityEvent.Schedule.EndsAt,
            ["timeZone"] = communityEvent.Schedule.TimeZoneId,
            ["attendance"] = communityEvent.AttendanceMode.ToString(),
            ["venue"] = VenueRecord(communityEvent.Venue),
            ["countryCode"] = communityEvent.Location.CountryCode,
            ["city"] = communityEvent.Location.CityName,
            ["hostName"] = communityEvent.HostName,
            ["contact"] = ContactRecord(communityEvent.Contact),
            ["capacity"] = communityEvent.Capacity.Maximum,
            ["going"] = communityEvent.Capacity.GoingCount,
            ["waitlisted"] = communityEvent.Capacity.WaitlistCount,
            ["checkedIn"] = communityEvent.Capacity.CheckedInCount,
            ["programme"] = communityEvent.AgendaItems
                .Select(item => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["title"] = item.Title,
                    ["description"] = item.Description,
                    ["startsAfterMinutes"] = item.StartOffsetMinutes
                })
                .ToList(),
            ["createdAt"] = communityEvent.CreatedAt,
            ["publishedAt"] = communityEvent.PublishedAt,
            ["cancelledAt"] = communityEvent.CancelledAt,
            ["cancellationReason"] = communityEvent.CancellationReason,
            ["deletedAt"] = communityEvent.DeletedAt
        };

    private static Dictionary<string, object?> SeriesRecord(EventSeries series) =>
        new(StringComparer.Ordinal)
        {
            ["seriesId"] = series.Id.Value,
            ["organisationId"] = series.OrganizationId?.Value,
            ["title"] = series.Title.Value,
            ["summary"] = series.Description.Summary,
            ["description"] = series.Description.Body,
            ["repeats"] = series.Recurrence.Describe(series.Schedule.FirstLocalDate),
            ["timeZone"] = series.Schedule.TimeZoneId,
            ["status"] = series.Status.ToString(),
            ["attendance"] = series.AttendanceMode.ToString(),
            ["venue"] = VenueRecord(series.Venue),
            ["hostName"] = series.HostName,
            ["contact"] = ContactRecord(series.Contact),
            ["createdAt"] = series.CreatedAt,
            ["publishedAt"] = series.PublishedAt,
            ["cancelledAt"] = series.CancelledAt,
            ["cancellationReason"] = series.CancellationReason,
            ["deletedAt"] = series.DeletedAt
        };

    private static Dictionary<string, object?> ResponseRecord(
        EventRsvp response, Dictionary<CommunityEventId, string> titles) =>
        new(StringComparer.Ordinal)
        {
            ["eventId"] = response.EventId.Value,
            ["event"] = titles.GetValueOrDefault(response.EventId),
            ["status"] = response.Status.ToString(),
            ["partySize"] = response.PartySize,
            ["note"] = response.Note,
            ["respondedAt"] = response.RespondedAt,
            ["checkedInAt"] = response.CheckedInAt,
            ["history"] = response.History
                .Select(entry => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["status"] = entry.Status.ToString(),
                    ["reason"] = entry.ChangedBy is null ? entry.Reason : null,
                    ["at"] = entry.OccurredAt
                })
                .ToList()
        };

    private static Dictionary<string, object?> MembershipRecord(
        OrganizationMembership membership, Dictionary<OrganizationId, string> names) =>
        new(StringComparer.Ordinal)
        {
            ["organisationId"] = membership.OrganizationId.Value,
            ["organisation"] = names.GetValueOrDefault(membership.OrganizationId),
            ["role"] = membership.Role.ToString(),
            ["status"] = membership.Status.ToString(),
            ["requestMessage"] = membership.RequestMessage,
            ["requestedAt"] = membership.RequestedAt,
            ["joinedAt"] = membership.JoinedAt,
            ["endedAt"] = membership.EndedAt,
            ["eventsAttended"] = membership.AttendedEventCount,
            ["history"] = membership.History
                .Select(entry => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["status"] = entry.Status.ToString(),
                    ["role"] = entry.Role.ToString(),
                    ["reason"] = entry.ChangedBy is null ? entry.Reason : null,
                    ["at"] = entry.OccurredAt
                })
                .ToList()
        };

    /// <summary>What each of the two wrote was written to the other, so either may have both.</summary>
    private static Dictionary<string, object?> OwnershipOfferRecord(
        OrganizationOwnershipOffer offer, UserId member, Dictionary<OrganizationId, string> names) =>
        new(StringComparer.Ordinal)
        {
            ["organisationId"] = offer.OrganizationId.Value,
            ["organisation"] = names.GetValueOrDefault(offer.OrganizationId),
            ["youOffered"] = offer.OfferedBy == member,
            ["message"] = offer.Message,
            ["status"] = offer.Status.ToString(),
            ["offeredAt"] = offer.OfferedAt,
            ["expiresAt"] = offer.ExpiresAt,
            ["answeredAt"] = offer.AnsweredAt,
            ["declineReason"] = offer.DeclineReason
        };

    /// <summary>That they created it, for one they no longer run.</summary>
    private static Dictionary<string, object?> CreationRecord(Organization organization) =>
        new(StringComparer.Ordinal)
        {
            ["organisationId"] = organization.Id.Value,
            ["name"] = organization.Name.Value,
            ["createdAt"] = organization.CreatedAt
        };

    private static Dictionary<string, object?> OrganisationRecord(Organization organization) =>
        new(StringComparer.Ordinal)
        {
            ["organisationId"] = organization.Id.Value,
            ["name"] = organization.Name.Value,
            ["type"] = organization.OrganizationTypeKey,
            ["summary"] = organization.Description.Summary,
            ["description"] = organization.Description.Body,
            ["mission"] = organization.Mission,
            ["vision"] = organization.Vision,
            ["status"] = organization.Status.ToString(),
            ["verification"] = organization.TrustMark.State.ToString(),
            ["verificationReason"] = organization.TrustMark.Reason,
            ["verificationDecidedAt"] = organization.TrustMark.DecidedAt,
            ["countryCode"] = organization.Location.CountryCode,
            ["city"] = organization.Location.CityName,
            ["contact"] = ContactRecord(organization.Contact),
            ["socialLinks"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["facebook"] = organization.SocialLinks.Facebook,
                ["instagram"] = organization.SocialLinks.Instagram,
                ["twitter"] = organization.SocialLinks.Twitter,
                ["youTube"] = organization.SocialLinks.YouTube,
                ["linkedIn"] = organization.SocialLinks.LinkedIn,
                ["tikTok"] = organization.SocialLinks.TikTok
            },
            ["createdAt"] = organization.CreatedAt,
            ["publishedAt"] = organization.PublishedAt,
            ["deletedAt"] = organization.DeletedAt
        };

    /// <summary>By the name of the organisation, which they belonged to when they made the link.</summary>
    private static Dictionary<string, object?> InvitationLinkRecord(
        OrganizationInvitationLink link, Dictionary<OrganizationId, string> names) =>
        new(StringComparer.Ordinal)
        {
            ["organisationId"] = link.OrganizationId.Value,
            ["organisation"] = names.GetValueOrDefault(link.OrganizationId),
            ["label"] = link.Label,
            ["createdAt"] = link.CreatedAt,
            ["expiresAt"] = link.ExpiresAt,
            ["openedAt"] = link.UsedAt,
            ["cancelledAt"] = link.CancelledAt
        };

    private static Dictionary<string, object?> ReportRecord(CommunityLifeReport report) =>
        new(StringComparer.Ordinal)
        {
            ["about"] = report.SubjectType.ToString(),
            ["subjectId"] = report.SubjectId,
            ["reason"] = report.Reason.ToString(),
            ["detail"] = report.Detail,
            ["status"] = report.Status.ToString(),
            ["reportedAt"] = report.CreatedAt,
            ["resolvedAt"] = report.ResolvedAt
        };

    private static Dictionary<string, object?> VenueRecord(EventVenue venue) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = venue.Name,
            ["addressLine1"] = venue.AddressLine1,
            ["addressLine2"] = venue.AddressLine2,
            ["landmark"] = venue.Landmark,
            ["postalCode"] = venue.PostalCode,
            ["latitude"] = venue.Latitude,
            ["longitude"] = venue.Longitude,
            ["onlineUrl"] = venue.OnlineUrl
        };

    private static Dictionary<string, object?> ContactRecord(ContactDetails contact) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = contact.ContactName,
            ["phone"] = contact.Phone,
            ["whatsApp"] = contact.WhatsApp,
            ["email"] = contact.Email,
            ["website"] = contact.Website
        };

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(CommunityLifePrivacy.Module, dataSet, [.. records]);
}
