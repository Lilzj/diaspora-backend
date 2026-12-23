using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Jobs.Application.Services;
using Diaspora.Modules.Jobs.Domain.Alerts;
using Diaspora.Modules.Jobs.Domain.Analytics;
using Diaspora.Modules.Jobs.Domain.Applications;
using Diaspora.Modules.Jobs.Domain.Candidates;
using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Interviews;
using Diaspora.Modules.Jobs.Domain.Offers;
using Diaspora.Modules.Jobs.Domain.Pipelines;
using Diaspora.Modules.Jobs.Domain.Policies;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Jobs.Domain.Reports;
using Diaspora.Modules.Jobs.Domain.Resumes;
using Diaspora.Modules.Jobs.Domain.Saved;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Jobs.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class JobsPrivacy
{
    public const string Module = JobsModuleMetadata.Name;

    // As somebody looking for work.
    public const string ProfileDataSet = "work profile";
    public const string ResumesDataSet = "CVs";
    public const string ApplicationsDataSet = "job applications";
    public const string InterviewsDataSet = "job interviews";
    public const string OffersDataSet = "job offers you received";
    public const string SavedJobsDataSet = "saved jobs";
    public const string AlertsDataSet = "job alerts";

    // As somebody who hires.
    public const string TeamsDataSet = "employer teams you belonged to";
    public const string EmployersDataSet = "employers only you ran that nobody applied to";
    public const string JobsDataSet = "jobs nobody else applied to";
    public const string UnsentOffersDataSet = "job offers you wrote and never sent";
    public const string EmployersKeptDataSet = "employers only you ran that other people applied to";
    public const string JobsKeptDataSet = "jobs other people applied to";
    public const string EmployerDetailsDataSet = "your details on those employers, their jobs and interviews";
    public const string NotesDataSet = "notes and interview feedback about people who applied to you";
    public const string EmployersWithTeamDataSet = "employers you own that other people help run";
    public const string UnderReviewDataSet = "employers and jobs under review";
    public const string SharedJobsDataSet = "jobs you posted for an employer you shared";
    public const string SharedNotesDataSet = "notes you wrote about applicants for an employer you shared";
    public const string InterviewerDataSet = "your name on interviews you held for somebody else's employer";

    public const string ReportsDataSet = "job reports you filed";
    public const string ModerationNotesDataSet = "moderation notes you wrote about jobs";

    // In the export only.
    public const string EmployersDataSetExported = "employers you belong to";
    public const string PostedJobsDataSet = "jobs you posted";
    public const string InterviewsHeldDataSet = "interviews you held";
    public const string OffersMadeDataSet = "job offers from employers you own";
    public const string ApplicantNotesWithheldDataSet = "notes and interview feedback about applicants";
    public const string ModerationNotesWithheldDataSet = "moderation notes on your jobs";
    public const string ModerationStateWithheldDataSet = "report counts and moderation state of your jobs";
    public const string ReportDecisionsWithheldDataSet = "moderators' notes on the reports you filed";

    /// <summary>
    /// What a candidate reads on their application, their interview, their offer and the job itself, once the
    /// employer behind it has gone.
    /// </summary>
    public const string EmployerClosedReason = "The employer closed their account.";

    public const string EmployersKeptReason =
        "They are closed, and kept for the people who applied. One that was a person rather than a company no longer "
        + "has a name, words or photos on it.";

    public const string JobsKeptReason =
        "They are closed, and the people waiting for an answer are told. They stay so that everybody who applied can "
        + "still see what for.";

    public const string EmployersWithTeamReason =
        "Other people still help run them, so they stay as they are until somebody else is an owner.";

    /// <summary>
    /// It says what goes and not that all of it does: a job that somebody applied to, and its employer, stay when the
    /// review has ended, closed and emptied like the others.
    /// </summary>
    public const string UnderReviewReason =
        "Closed to applicants, and under review. Your details on them are deleted when the review ends.";

    public const string SharedJobsReason =
        "They belong to the employer and stay with it. They show you as a deleted member.";

    public const string SharedNotesReason =
        "They are part of the employer's own record of who applied, and stay with it.";

    public const string ReportsReason =
        "Kept word for word, for whoever is responsible for what you reported. They no longer say that it was you.";

    public const string ModerationNotesReason =
        "Notes written as staff belong to the record of what they are about, and stay with it.";

    public const string ApplicantNotesWithheldReason =
        "What an employer writes about an applicant for itself is not shown to the applicant, and is about somebody "
        + "other than whoever wrote it.";

    public const string ModerationNotesWithheldReason = "Moderators' notes are the safety team's private record.";

    public const string ModerationStateWithheldReason =
        "How often something was reported, and whether it is held for review, is the safety team's record.";
}

/// <summary>
/// Erases what a member did in Jobs, on both sides of it: looked for work, and hired (22 Dec 2026, PR 5a).
/// <para>
/// <b>Looking for work, everything goes.</b> An application still open is withdrawn first, an interview still to
/// come called off and an offer still open declined, so that the employer hears it from the platform rather than
/// from an empty chair. Then the profile, CVs, applications, interviews, offers, saved jobs and alerts are purged,
/// the ones an employer accepted too, with the files the applications brought.
/// </para>
/// <para>
/// <b>An employer other people run they leave.</b> Being its only owner refuses the account's deletion
/// (<c>EmployerOwnershipBlockers</c>), so one that is found here lost its other owner in between, and stays.
/// </para>
/// <para>
/// <b>An employer only they ran closes</b>, with its jobs, and everybody still waiting is told: their application
/// ends, their interview is called off, their offer is withdrawn, each saying that the employer closed.
/// </para>
/// <para>
/// <b>A job somebody else applied to stays, archived.</b> Their application holds no copy of its title, so without
/// it their own list would name nothing; and the employer stays while one of its jobs does. What says how to reach
/// the member and where goes from both, from the interviews held there, and from an employer that was a person its
/// name, words and photographs as well. A job nobody else applied to is purged, with its stages and figures, and
/// an employer with none left goes with them.
/// </para>
/// <para>
/// <b>What was written about the applicants there goes</b>: it was for an employer that no longer exists, and is
/// about them. What the applicants were told stays theirs.
/// </para>
/// <para>
/// <b>Left as it is:</b> an employer or a job a moderator has taken down, beyond closing it to applicants (Q13); and
/// what they did for an employer that carries on, which keeps pointing at the anonymised account, but for their
/// name on somebody's interview panel. <b>Reports they filed</b> stay word for word and no longer say whose they
/// are: one member may report a job once, and a unique index says so.
/// </para>
/// <para>
/// <b>When a review has ended (23 Dec 2026)</b> the job is one like any other. Its state cannot say so, because a job
/// has the same one while it is looked at and after it was taken down for good: <see cref="IErasureReviews"/> is asked.
/// </para>
/// <para>
/// <b>When nobody can complain any more</b> (<see cref="IErasureContext.IsComplaintsPeriodOver"/>) the reports about
/// the jobs of an employer that stays go, and so does what moderators wrote about the ones that stay. An employer that
/// goes altogether takes the reports about its jobs along: no later run could find them, and Trust keeps the same with
/// its case until then.
/// </para>
/// <para>
/// A CV, a certificate or a portfolio picture is an upload Media holds and nothing in this module ever claimed:
/// Media's own erasure takes it, as one attached to nothing. It is not erased by the identifier written here,
/// which is whatever the app sent, and may name a photograph somebody else still has in a conversation.
/// </para>
/// </summary>
public sealed class JobsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly JobMediaClaimer _media;
    private readonly IAuditStampScrubber _stamps;
    private readonly IErasureReviews _reviews;
    private readonly IErasureContext _erasure;
    private readonly IClock _clock;

    public JobsDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        JobMediaClaimer media,
        IAuditStampScrubber stamps,
        IErasureReviews reviews,
        IErasureContext erasure,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _stamps = stamps;
        _reviews = reviews;
        _erasure = erasure;
        _clock = clock;
    }

    public string Module => JobsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        // Before anything goes: what each message has to say is read from the rows as they are.
        await EndAsync(member, plan, cancellationToken);
        await RemoveAsync(member, plan, cancellationToken);

        // Whether or not a report was found: a run that stopped in between has already cut the link that finds it.
        await _stamps.ScrubAsync<JobReport>(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>
    /// The first phase: everything somebody else is waiting on comes to an end, through the domain, so that each
    /// of them is told.
    /// </summary>
    private Task EndAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                EndTheirSearch(member, plan.Search, now);
                CloseTheirEmployers(member, plan.Hiring, now);

                plan.Hiring.TeamsLeft.ForEach(employer => employer.RemoveMember(member, now));
                plan.Hiring.Panels.ForEach(
                    interview => interview.ForgetInterviewer(member, MemberProfile.ErasedDisplayName));
                plan.Reports.ForEach(report => report.ForgetReporter());

                return Task.CompletedTask;
            },
            cancellationToken);

    private static void EndTheirSearch(UserId member, Search search, DateTimeOffset now)
    {
        foreach (var interview in search.Interviews.Where(interview => interview.IsUpcoming(now)))
        {
            interview.Cancel(reason: null, now, cancelledBy: member);
        }

        foreach (var offer in search.Offers.Where(offer => offer.IsAwaitingResponse(now)))
        {
            offer.Reject(now, member);
        }

        foreach (var application in search.Applications.Where(application => application.IsActive))
        {
            application.Withdraw(now, member);
            search.JobOf(application.PostingId)?.ApplyApplicationDelta(-1);
        }
    }

    private static void CloseTheirEmployers(UserId member, Hiring hiring, DateTimeOffset now)
    {
        foreach (var interview in hiring.Interviews.Where(interview => interview.IsUpcoming(now)))
        {
            interview.Cancel(JobsPrivacy.EmployerClosedReason, now);
        }

        foreach (var offer in hiring.Offers.Where(offer => offer.IsAwaitingResponse(now)))
        {
            offer.Withdraw(JobsPrivacy.EmployerClosedReason, now);
        }

        foreach (var application in hiring.Applications.Where(application => application.IsActive))
        {
            application.EndWithEmployer(now, JobsPrivacy.EmployerClosedReason);
        }

        foreach (var posting in hiring.Closing)
        {
            // Closed before it is archived: a closing is what ends the advertising paid for it, and archiving
            // alone says nothing of the kind.
            if (JobStatusTransitions.CanTransition(posting.Status, JobStatus.Expired))
            {
                posting.MoveTo(JobStatus.Expired, now, changedBy: null, JobsPrivacy.EmployerClosedReason);
            }

            posting.MoveTo(JobStatus.Archived, now, changedBy: null, JobsPrivacy.EmployerClosedReason);
        }

        hiring.EmployersClosing.ForEach(employer => employer.Close(member, now));
    }

    /// <summary>
    /// The second phase: the stored files first, then what goes for good, and what says who they were from what
    /// stays.
    /// </summary>
    private Task RemoveAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var owner in FileOwners(plan))
                {
                    await _media.EraseAsync(owner, cancellationToken);
                }

                RemoveTheirSearch(plan.Search);
                RemoveTheirEmployers(member, plan.Hiring);
            },
            cancellationToken);

    /// <summary>
    /// What holds a file that has to go: each application of theirs, whatever is purged, and an employer that is a
    /// person with the jobs it keeps, whose pictures are of them. Media is asked by the owner and never by an
    /// identifier a row holds.
    /// </summary>
    private static List<Guid> FileOwners(Plan plan) =>
    [
        .. plan.Search.Applications.Select(application => application.Id.Value),
        .. plan.Hiring.JobsRemoved.Select(posting => posting.Id.Value),
        .. plan.Hiring.EmployersRemoved.Select(employer => employer.Id.Value),
        .. plan.Hiring.JobsToForget
            .Where(posting => plan.Hiring.IsAPersons(posting))
            .Select(posting => posting.Id.Value),
        .. plan.Hiring.EmployersToForget.Where(employer => employer.IsAPerson).Select(employer => employer.Id.Value),
    ];

    private void RemoveTheirSearch(Search search)
    {
        // Those withdrawn have left the count already, in this run or when the member withdrew them.
        foreach (var application in search.Applications
                     .Where(application => !application.IsDeleted && application.Status != ApplicationStatus.Withdrawn))
        {
            search.JobOf(application.PostingId)?.ApplyApplicationDelta(-1);
        }

        search.Saved.ForEach(saved => search.JobOf(saved.PostingId)?.ApplySaveDelta(-1));

        _purge.PurgeRange(search.Interviews);
        _purge.PurgeRange(search.Offers);
        _purge.PurgeRange(search.Applications);
        _purge.PurgeRange(search.Resumes);
        _purge.PurgeRange(search.Alerts);
        _purge.PurgeRange(search.Profiles);
        _dbContext.Set<SavedJob>().RemoveRange(search.Saved);
    }

    private void RemoveTheirEmployers(UserId member, Hiring hiring)
    {
        _purge.PurgeRange(hiring.UnsentOffers);
        _purge.PurgeRange(hiring.JobsRemoved);
        _purge.PurgeRange(hiring.EmployersRemoved);
        _dbContext.Set<HiringPipeline>().RemoveRange(hiring.StagesRemoved);
        _dbContext.Set<JobAnalytics>().RemoveRange(hiring.FiguresRemoved);
        _dbContext.Set<SavedJob>().RemoveRange(hiring.SavesOfJobsRemoved);
        _dbContext.Set<JobReport>().RemoveRange(hiring.ReportsAbout);
        _dbContext.RemoveRange(hiring.NotesAbout);

        hiring.Noted.ForEach(application => application.ForgetEmployerNotes());
        hiring.WithFeedback.ForEach(interview => interview.ForgetFeedback());

        hiring.InterviewsToForget.ForEach(
            interview => interview.ForgetEmployer(member, MemberProfile.ErasedDisplayName));
        hiring.JobsToForget.ForEach(posting => posting.ForgetOwner(hiring.IsAPersons(posting)));
        hiring.EmployersToForget.ForEach(employer => employer.ForgetOwner());
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var search = await PlanSearchAsync(member, tracking, cancellationToken);

        return new Plan
        {
            Search = search,
            Hiring = await PlanHiringAsync(member, search, tracking, cancellationToken),
            Reports = await Read<JobReport>(tracking)
                .Where(report => report.ReportedBy == member)
                .ToListAsync(cancellationToken),
            ModerationNotes = await Read<JobPosting>(tracking: false)
                .SelectMany(posting => posting.ModerationNotes)
                .CountAsync(note => note.AuthorId == member, cancellationToken)
        };
    }

    private async Task<Search> PlanSearchAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var profiles = await Read<CandidateProfile>(tracking)
            .AsSplitQuery()
            .Where(profile => profile.UserId == member)
            .ToListAsync(cancellationToken);

        var applications = await Read<JobApplication>(tracking)
            .AsSplitQuery()
            .Where(application => application.ApplicantUserId == member)
            .ToListAsync(cancellationToken);

        var candidateIds = profiles.Select(profile => profile.Id).ToList();
        var applicationIds = applications.Select(application => application.Id).ToList();

        var saved = await Read<SavedJob>(tracking)
            .Where(row => row.UserId == member)
            .ToListAsync(cancellationToken);

        // Read to settle their counts, which a preview does not do.
        var counted = applications.Select(application => application.PostingId)
            .Concat(saved.Select(row => row.PostingId))
            .Distinct()
            .ToList();

        return new Search
        {
            Profiles = profiles,
            Applications = applications,
            Saved = saved,
            Resumes = await Read<Resume>(tracking).Where(resume => resume.UserId == member).ToListAsync(cancellationToken),
            Alerts = await Read<JobAlert>(tracking).Where(alert => alert.UserId == member).ToListAsync(cancellationToken),
            Interviews = await Read<Interview>(tracking)
                .Where(interview => applicationIds.Contains(interview.ApplicationId)
                                    || candidateIds.Contains(interview.CandidateId))
                .ToListAsync(cancellationToken),
            Offers = await Read<JobOffer>(tracking)
                .Where(offer => applicationIds.Contains(offer.ApplicationId) || candidateIds.Contains(offer.CandidateId))
                .ToListAsync(cancellationToken),
            Jobs = tracking && counted.Count > 0
                ? (await Read<JobPosting>(tracking: true)
                    .AsSplitQuery()
                    .Where(posting => counted.Contains(posting.Id))
                    .ToListAsync(cancellationToken)).ToDictionary(posting => posting.Id)
                : []
        };
    }

    private async Task<Hiring> PlanHiringAsync(
        UserId member, Search search, bool tracking, CancellationToken cancellationToken)
    {
        var employers = await Read<EmployerProfile>(tracking)
            .AsSplitQuery()
            .Where(employer => employer.Members.Any(row => row.UserId == member))
            .ToListAsync(cancellationToken);

        var onlyOwner = employers
            .Where(employer => employer.RoleOf(member) == EmployerMemberRole.Owner
                               && !employer.Members.Any(
                                   row => row.Role == EmployerMemberRole.Owner && row.UserId != member))
            .ToList();

        // Closed or deleted, it has nothing left for the rest of the team to run.
        var withTeam = onlyOwner
            .Where(employer => employer.Members.Count > 1
                               && !employer.IsDeleted
                               && employer.Status != EmployerStatus.Closed)
            .ToList();

        var theirs = onlyOwner.Except(withTeam).ToList();
        var ids = theirs.Select(employer => employer.Id).ToList();

        var postings = await Read<JobPosting>(tracking)
            .AsSplitQuery()
            .Where(posting => ids.Contains(posting.EmployerId))
            .ToListAsync(cancellationToken);

        var applications = await Read<JobApplication>(tracking)
            .AsSplitQuery()
            .Where(application => ids.Contains(application.EmployerId) && application.ApplicantUserId != member)
            .ToListAsync(cancellationToken);

        // Everybody's but their own, which goes with their applications.
        var own = search.Interviews.Select(interview => interview.Id).ToList();
        var interviews = await Read<Interview>(tracking)
            .Where(interview => ids.Contains(interview.EmployerId) && !own.Contains(interview.Id))
            .ToListAsync(cancellationToken);

        var ownOffers = search.Offers.Select(offer => offer.Id).ToList();
        var offers = await Read<JobOffer>(tracking)
            .Where(offer => ids.Contains(offer.EmployerId) && !ownOffers.Contains(offer.Id))
            .ToListAsync(cancellationToken);

        var panels = await Read<Interview>(tracking)
            .Where(interview => interview.Participants.Any(row => row.UserId == member)
                                && !ids.Contains(interview.EmployerId)
                                && !own.Contains(interview.Id))
            .ToListAsync(cancellationToken);

        // What a moderator has taken down stays as it is, and so does whoever posted it.
        var suspended = theirs
            .Where(employer => employer.Status == EmployerStatus.Suspended)
            .Select(employer => employer.Id)
            .ToHashSet();
        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Job,
            postings.Where(posting => posting.ModerationState == JobModerationState.Hidden)
                .Select(posting => posting.Id.Value)
                .ToList(),
            cancellationToken);
        var held = postings
            .Where(posting => waiting.Contains(posting.Id.Value) || suspended.Contains(posting.EmployerId))
            .ToList();
        var employersHeld = theirs
            .Where(employer => suspended.Contains(employer.Id) || held.Exists(posting => posting.EmployerId == employer.Id))
            .ToList();

        // Whatever became of the application, and whether or not the job was deleted since: it is theirs to look at.
        var appliedTo = applications.Select(application => application.PostingId).ToHashSet();
        var kept = postings.Except(held).Where(posting => appliedTo.Contains(posting.Id)).ToList();
        var removed = postings.Except(held).Except(kept).ToList();
        var keptIds = kept.Select(posting => posting.Id).ToHashSet();
        var removedIds = removed.Select(posting => posting.Id).ToList();

        // A closed one other people still belong to stays too: their membership is a row of its own.
        var employersKept = theirs.Except(employersHeld)
            .Where(employer => employer.Members.Count > 1 || kept.Exists(posting => posting.EmployerId == employer.Id))
            .ToList();

        var people = theirs.Where(employer => employer.IsAPerson).Select(employer => employer.Id).ToHashSet();
        var heldIds = held.Select(posting => posting.Id).ToList();
        var complaintsOver = _erasure.IsComplaintsPeriodOver(member.Value);

        // A report names the employer and not the member, so with the employer goes the only way to find it later.
        var employersRemoved = theirs.Except(employersHeld).Except(employersKept).ToList();
        var reportedAt = complaintsOver ? ids : employersRemoved.Select(employer => employer.Id).ToList();

        return new Hiring
        {
            ComplaintsOver = complaintsOver,
            ReportsAbout = reportedAt.Count == 0
                ? []
                : await Read<JobReport>(tracking)
                    .Where(report => reportedAt.Contains(report.EmployerId) && !heldIds.Contains(report.PostingId))
                    .ToListAsync(cancellationToken),
            NotesAbout = complaintsOver ? kept.SelectMany(posting => posting.ModerationNotes).ToList() : [],

            TeamsLeft = employers.Except(onlyOwner).ToList(),
            WithTeam = withTeam.Count,
            UnderReview = held.Count + employersHeld.Count,
            People = people,

            EmployersClosing = theirs
                .Where(employer => !employer.IsDeleted
                                   && employer.Status is not (EmployerStatus.Closed or EmployerStatus.Suspended))
                .ToList(),
            EmployersKept = employersKept.Count,
            EmployersRemoved = employersRemoved,
            EmployersToForget = employersKept.Where(employer => employer.HoldsOwnersDetails).ToList(),

            // One that goes only has to be closed if somebody could still find it.
            Closing = postings
                .Where(posting => !posting.IsDeleted
                                  && posting.Status != JobStatus.Archived
                                  && (!removedIds.Contains(posting.Id)
                                      || JobStatusTransitions.CanTransition(posting.Status, JobStatus.Expired)))
                .ToList(),
            JobsKept = kept.Count,
            JobsRemoved = removed,
            JobsToForget = kept
                .Where(posting => posting.HoldsOwnersDetails(ofAPerson: people.Contains(posting.EmployerId)))
                .ToList(),
            StagesRemoved = await Read<HiringPipeline>(tracking)
                .Where(pipeline => removedIds.Contains(pipeline.PostingId))
                .ToListAsync(cancellationToken),
            FiguresRemoved = await Read<JobAnalytics>(tracking)
                .Where(analytics => removedIds.Contains(analytics.PostingId))
                .ToListAsync(cancellationToken),
            SavesOfJobsRemoved = await Read<SavedJob>(tracking)
                .Where(saved => removedIds.Contains(saved.PostingId) && saved.UserId != member)
                .ToListAsync(cancellationToken),

            Applications = applications,
            Interviews = interviews,
            Offers = offers,
            UnsentOffers = offers
                .Where(offer => offer.Status == OfferStatus.Draft && !held.Exists(posting => posting.Id == offer.PostingId))
                .ToList(),
            Noted = applications
                .Where(application => application.EmployerNoteCount > 0 && keptIds.Contains(application.PostingId))
                .ToList(),
            Notes = applications
                .Where(application => keptIds.Contains(application.PostingId))
                .Sum(application => application.EmployerNoteCount),
            WithFeedback = interviews
                .Where(interview => interview.Feedback is not null && keptIds.Contains(interview.PostingId))
                .ToList(),
            InterviewsToForget = interviews
                .Where(interview => keptIds.Contains(interview.PostingId)
                                    && interview.HoldsDetailsOf(member, MemberProfile.ErasedDisplayName))
                .ToList(),

            Panels = panels
                .Where(interview => interview.NamesInterviewer(member, MemberProfile.ErasedDisplayName))
                .ToList(),
            SharedJobs = await Read<JobPosting>(tracking: false)
                .CountAsync(
                    posting => posting.CreatedByUserId == member && !ids.Contains(posting.EmployerId), cancellationToken),
            SharedNotes = await Read<JobApplication>(tracking: false)
                .Where(application => application.ApplicantUserId != member && !ids.Contains(application.EmployerId))
                .SelectMany(application => application.History)
                .CountAsync(
                    entry => entry.ActorId == member
                             && !entry.IsVisibleToCandidate
                             && entry.Note != null
                             && (entry.Kind == ApplicationEventKind.NoteAdded
                                 || entry.Kind == ApplicationEventKind.StatusChanged),
                    cancellationToken)
        };
    }

    /// <summary>Every row of one kind, deleted ones included.</summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(JobsPrivacy.ProfileDataSet, plan.Search.Profiles.Count),
        Deleted(JobsPrivacy.ResumesDataSet, plan.Search.Resumes.Count),
        Deleted(JobsPrivacy.ApplicationsDataSet, plan.Search.Applications.Count),
        Deleted(JobsPrivacy.InterviewsDataSet, plan.Search.Interviews.Count),

        // One an employer drafted and never sent goes too, and is not mentioned: they were never told of it.
        Deleted(JobsPrivacy.OffersDataSet, plan.Search.OffersReceived),
        Deleted(JobsPrivacy.SavedJobsDataSet, plan.Search.Saved.Count),
        Deleted(JobsPrivacy.AlertsDataSet, plan.Search.Alerts.Count),
        Deleted(JobsPrivacy.TeamsDataSet, plan.Hiring.TeamsLeft.Count),
        Deleted(JobsPrivacy.EmployersDataSet, plan.Hiring.EmployersRemoved.Count),
        Deleted(JobsPrivacy.JobsDataSet, plan.Hiring.JobsRemoved.Count),
        Deleted(JobsPrivacy.UnsentOffersDataSet, plan.Hiring.UnsentOffers.Count),
        Retained(JobsPrivacy.EmployersKeptDataSet, plan.Hiring.EmployersKept, JobsPrivacy.EmployersKeptReason),
        Retained(JobsPrivacy.JobsKeptDataSet, plan.Hiring.JobsKept, JobsPrivacy.JobsKeptReason),
        Anonymized(
            JobsPrivacy.EmployerDetailsDataSet,
            plan.Hiring.EmployersToForget.Count + plan.Hiring.JobsToForget.Count + plan.Hiring.InterviewsToForget.Count),
        Deleted(JobsPrivacy.NotesDataSet, plan.Hiring.Notes + plan.Hiring.WithFeedback.Count),
        Retained(JobsPrivacy.EmployersWithTeamDataSet, plan.Hiring.WithTeam, JobsPrivacy.EmployersWithTeamReason),
        KeptUntil.ReviewEnds(
            JobsPrivacy.Module, JobsPrivacy.UnderReviewDataSet, plan.Hiring.UnderReview, JobsPrivacy.UnderReviewReason),
        Retained(JobsPrivacy.SharedJobsDataSet, plan.Hiring.SharedJobs, JobsPrivacy.SharedJobsReason),
        Retained(JobsPrivacy.SharedNotesDataSet, plan.Hiring.SharedNotes, JobsPrivacy.SharedNotesReason),
        Anonymized(JobsPrivacy.InterviewerDataSet, plan.Hiring.Panels.Count),
        Retained(JobsPrivacy.ReportsDataSet, plan.Reports.Count, JobsPrivacy.ReportsReason),
        Retained(JobsPrivacy.ModerationNotesDataSet, plan.ModerationNotes, JobsPrivacy.ModerationNotesReason),
        .. KeptUntil.SafetyRecordsThatGo(JobsPrivacy.Module, plan.Hiring.SafetyRecords),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(JobsPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(JobsPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept, with the reason; reported the same on every run that finds it.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(JobsPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(JobsPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required Search Search { get; init; }

        public required Hiring Hiring { get; init; }

        public required List<JobReport> Reports { get; init; }

        public required int ModerationNotes { get; init; }
    }

    /// <summary>The member as somebody looking for work. All of it goes.</summary>
    private sealed class Search
    {
        public required List<CandidateProfile> Profiles { get; init; }

        public required List<Resume> Resumes { get; init; }

        public required List<JobApplication> Applications { get; init; }

        public required List<Interview> Interviews { get; init; }

        public required List<JobOffer> Offers { get; init; }

        public required List<SavedJob> Saved { get; init; }

        public required List<JobAlert> Alerts { get; init; }

        /// <summary>The jobs whose count of applications or saves they are in. Empty in a preview.</summary>
        public required Dictionary<JobPostingId, JobPosting> Jobs { get; init; }

        public int OffersReceived => Offers.Count(offer => offer.IsVisibleToCandidate);

        public JobPosting? JobOf(JobPostingId id) => Jobs.GetValueOrDefault(id);
    }

    /// <summary>The member as somebody who hires, for an employer of their own or somebody else's.</summary>
    private sealed class Hiring
    {
        public required List<EmployerProfile> TeamsLeft { get; init; }

        public required int WithTeam { get; init; }

        public required int UnderReview { get; init; }

        /// <summary>Those of their employers that are a person rather than an organization.</summary>
        public required HashSet<EmployerProfileId> People { get; init; }

        public required List<EmployerProfile> EmployersClosing { get; init; }

        public required int EmployersKept { get; init; }

        public required List<EmployerProfile> EmployersRemoved { get; init; }

        public required List<EmployerProfile> EmployersToForget { get; init; }

        public required List<JobPosting> Closing { get; init; }

        public required int JobsKept { get; init; }

        public required List<JobPosting> JobsRemoved { get; init; }

        public required List<JobPosting> JobsToForget { get; init; }

        public required List<HiringPipeline> StagesRemoved { get; init; }

        public required List<JobAnalytics> FiguresRemoved { get; init; }

        public required List<SavedJob> SavesOfJobsRemoved { get; init; }

        /// <summary>Other people's applications to their employers' jobs, and what came of them.</summary>
        public required List<JobApplication> Applications { get; init; }

        public required List<Interview> Interviews { get; init; }

        public required List<JobOffer> Offers { get; init; }

        public required List<JobOffer> UnsentOffers { get; init; }

        public required List<JobApplication> Noted { get; init; }

        public required int Notes { get; init; }

        public required List<Interview> WithFeedback { get; init; }

        public required List<Interview> InterviewsToForget { get; init; }

        /// <summary>Interviews of an employer that carries on, where the panel still names them.</summary>
        public required List<Interview> Panels { get; init; }

        public required int SharedJobs { get; init; }

        public required int SharedNotes { get; init; }

        public required bool ComplaintsOver { get; init; }

        /// <summary>
        /// What other people reported about their jobs. While a complaint may need it, only about those of an employer
        /// that goes altogether.
        /// </summary>
        public required List<JobReport> ReportsAbout { get; init; }

        /// <summary>What moderators wrote about the jobs that stay. The same.</summary>
        public required List<JobModerationNote> NotesAbout { get; init; }

        public int? SafetyRecords => ComplaintsOver ? ReportsAbout.Count + NotesAbout.Count : null;

        public bool IsAPersons(JobPosting posting) => People.Contains(posting.EmployerId);
    }
}

/// <summary>
/// Gives a member back what they told Jobs, as somebody looking for work and as somebody who hires
/// (22 Dec 2026, PR 5a).
/// <para>
/// The history of an application is the part its candidate can see, and an interview comes with the feedback that
/// was written for them. What an employer wrote about an applicant for itself is named as withheld to both: to one
/// because it was never shown to them, to the other because it is about somebody else. No other member's
/// identifier, and no name but an employer's own.
/// </para>
/// </summary>
public sealed class JobsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public JobsDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => JobsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var profiles = await Rows<CandidateProfile>()
            .AsSplitQuery()
            .Where(profile => profile.UserId == member)
            .ToListAsync(cancellationToken);
        var candidateIds = profiles.Select(profile => profile.Id).ToList();

        var resumes = await Rows<Resume>()
            .Where(resume => resume.UserId == member)
            .OrderBy(resume => resume.CreatedAt)
            .ToListAsync(cancellationToken);

        var applications = await Rows<JobApplication>()
            .AsSplitQuery()
            .Where(application => application.ApplicantUserId == member)
            .OrderBy(application => application.SubmittedAt)
            .ToListAsync(cancellationToken);
        var applicationIds = applications.Select(application => application.Id).ToList();

        var interviews = await Rows<Interview>()
            .Where(interview => applicationIds.Contains(interview.ApplicationId)
                                || candidateIds.Contains(interview.CandidateId))
            .OrderBy(interview => interview.CreatedAt)
            .ToListAsync(cancellationToken);

        var offers = await Rows<JobOffer>()
            .Where(offer => applicationIds.Contains(offer.ApplicationId) || candidateIds.Contains(offer.CandidateId))
            .OrderBy(offer => offer.CreatedAt)
            .ToListAsync(cancellationToken);

        var saved = await Rows<SavedJob>()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var alerts = await Rows<JobAlert>()
            .Where(alert => alert.UserId == member)
            .OrderBy(alert => alert.CreatedAt)
            .ToListAsync(cancellationToken);

        var reports = await Rows<JobReport>()
            .Where(report => report.ReportedBy == member)
            .OrderBy(report => report.CreatedAt)
            .ToListAsync(cancellationToken);

        var employers = await Rows<EmployerProfile>()
            .AsSplitQuery()
            .Where(employer => employer.Members.Any(row => row.UserId == member))
            .OrderBy(employer => employer.CreatedAt)
            .ToListAsync(cancellationToken);

        var posted = await Rows<JobPosting>()
            .AsSplitQuery()
            .Where(posting => posting.CreatedByUserId == member)
            .OrderBy(posting => posting.CreatedAt)
            .ToListAsync(cancellationToken);

        var held = await Rows<Interview>()
            .Where(interview => interview.Participants.Any(row => row.UserId == member))
            .OrderBy(interview => interview.CreatedAt)
            .ToListAsync(cancellationToken);

        // The ones never sent as well: an erasure deletes those, and this is the only copy they can take.
        var owned = employers
            .Where(employer => employer.RoleOf(member) == EmployerMemberRole.Owner)
            .Select(employer => employer.Id)
            .ToList();
        var made = await Rows<JobOffer>()
            .Where(offer => owned.Contains(offer.EmployerId) && !candidateIds.Contains(offer.CandidateId))
            .OrderBy(offer => offer.CreatedAt)
            .ToListAsync(cancellationToken);

        var names = await NamesAsync(
            [
                .. applications.Select(application => application.PostingId),
                .. interviews.Select(interview => interview.PostingId),
                .. offers.Select(offer => offer.PostingId),
                .. saved.Select(row => row.PostingId),
                .. reports.Select(report => report.PostingId),
                .. posted.Select(posting => posting.Id),
                .. held.Select(interview => interview.PostingId),
                .. made.Select(offer => offer.PostingId),
            ],
            cancellationToken);

        return
        [
            Section(JobsPrivacy.ProfileDataSet, profiles.Select(Profile)),
            Section(JobsPrivacy.ResumesDataSet, resumes.Select(ResumeRecord)),
            Section(JobsPrivacy.ApplicationsDataSet, applications.Select(row => Application(row, names))),
            Section(JobsPrivacy.InterviewsDataSet, interviews.Select(row => InterviewRecord(row, names))),
            Section(
                JobsPrivacy.OffersDataSet,
                offers.Where(offer => offer.IsVisibleToCandidate).Select(row => Offer(row, names, received: true))),
            Section(
                JobsPrivacy.SavedJobsDataSet,
                saved.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["job"] = names.JobOf(row.PostingId),
                    ["employer"] = names.EmployerOf(row.PostingId),
                    ["note"] = row.Note,
                    ["remindBeforeClosing"] = row.RemindBeforeClosing,
                    ["savedAt"] = row.CreatedAt,
                })),
            Section(JobsPrivacy.AlertsDataSet, alerts.Select(Alert)),
            Section(
                JobsPrivacy.EmployersDataSetExported,
                employers.Select(employer => Employer(employer, member))),
            Section(
                JobsPrivacy.PostedJobsDataSet,
                posted.Select(posting => Posting(posting, names, ownsTheEmployer: owned.Contains(posting.EmployerId)))),
            Section(JobsPrivacy.InterviewsHeldDataSet, held.Select(row => InterviewHeld(row, member, names))),
            Section(JobsPrivacy.OffersMadeDataSet, made.Select(row => Offer(row, names, received: false))),
            Section(
                JobsPrivacy.ReportsDataSet,
                reports.Select(report => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["job"] = names.JobOf(report.PostingId),
                    ["reason"] = report.Reason.ToString(),
                    ["detail"] = report.Detail,
                    ["status"] = report.Status.ToString(),
                    ["reportedAt"] = report.CreatedAt,
                    ["decidedAt"] = report.ResolvedAt,
                })),
            Withheld(JobsPrivacy.ApplicantNotesWithheldDataSet, JobsPrivacy.ApplicantNotesWithheldReason),
            Withheld(JobsPrivacy.ModerationNotesWithheldDataSet, JobsPrivacy.ModerationNotesWithheldReason),
            Withheld(JobsPrivacy.ModerationStateWithheldDataSet, JobsPrivacy.ModerationStateWithheldReason),
            Withheld(JobsPrivacy.ReportDecisionsWithheldDataSet, JobsPrivacy.ModerationNotesWithheldReason),
        ];
    }

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    /// <summary>What each job is called, and whose it is, by the job.</summary>
    private async Task<JobNames> NamesAsync(IEnumerable<JobPostingId> postings, CancellationToken cancellationToken)
    {
        var ids = postings.Distinct().ToList();

        var titles = await Rows<JobPosting>()
            .Where(posting => ids.Contains(posting.Id))
            .Select(posting => new { posting.Id, Title = posting.Title.Value, posting.EmployerId })
            .ToListAsync(cancellationToken);

        var employerIds = titles.Select(row => row.EmployerId).Distinct().ToList();

        var employers = await Rows<EmployerProfile>()
            .Where(employer => employerIds.Contains(employer.Id))
            .Select(employer => new { employer.Id, Name = employer.Identity.DisplayName })
            .ToDictionaryAsync(row => row.Id, row => row.Name, cancellationToken);

        return new JobNames(titles.ToDictionary(
            row => row.Id,
            row => (row.Title, employers.GetValueOrDefault(row.EmployerId))));
    }

    private sealed class JobNames(Dictionary<JobPostingId, (string Title, string? Employer)> jobs)
    {
        public string? JobOf(JobPostingId id) => jobs.TryGetValue(id, out var job) ? job.Title : null;

        public string? EmployerOf(JobPostingId id) => jobs.TryGetValue(id, out var job) ? job.Employer : null;
    }

    // ── As somebody looking for work ─────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Profile(CandidateProfile profile) =>
        new(StringComparer.Ordinal)
        {
            ["headline"] = profile.Headline.Headline,
            ["summary"] = profile.Headline.Summary,
            ["country"] = profile.CountryCode,
            ["city"] = profile.CityName,
            ["visibility"] = profile.Visibility.ToString(),
            ["isOpenToWork"] = profile.IsOpenToWork,
            ["remotePreference"] = profile.RemotePreference.ToString(),
            ["salaryExpected"] = profile.SalaryExpectation.Minimum,
            ["salaryCurrency"] = profile.SalaryExpectation.CurrencyCode,
            ["salaryPeriod"] = profile.SalaryExpectation.Period?.ToString(),
            ["experienceLevel"] = profile.ExperienceLevel.ToString(),
            ["highestEducation"] = profile.HighestEducation.ToString(),
            ["noticePeriodDays"] = profile.NoticePeriodDays,
            ["skills"] = List(profile.Skills, skill => new(StringComparer.Ordinal)
            {
                ["name"] = skill.DisplayName,
                ["proficiency"] = skill.Proficiency.ToString(),
                ["years"] = skill.YearsOfExperience,
            }),
            ["experience"] = List(profile.Experience, job => new(StringComparer.Ordinal)
            {
                ["title"] = job.Title,
                ["organization"] = job.Organization,
                ["country"] = job.CountryCode,
                ["city"] = job.CityName,
                ["from"] = job.Period.Start,
                ["to"] = job.Period.End,
                ["description"] = job.Description,
            }),
            ["education"] = List(profile.Education, study => new(StringComparer.Ordinal)
            {
                ["institution"] = study.Institution,
                ["qualification"] = study.Qualification,
                ["field"] = study.FieldOfStudy,
                ["level"] = study.Level.ToString(),
                ["country"] = study.CountryCode,
                ["from"] = study.Period.Start,
                ["to"] = study.Period.End,
            }),
            ["certifications"] = List(profile.Certifications, certificate => new(StringComparer.Ordinal)
            {
                ["name"] = certificate.Name,
                ["issuer"] = certificate.Issuer,
                ["credentialId"] = certificate.CredentialId,
                ["country"] = certificate.CountryCode,
                ["issuedOn"] = certificate.IssuedOn,
                ["expiresOn"] = certificate.ExpiresOn,
                ["mediaId"] = certificate.MediaId,
            }),
            ["languages"] = List(profile.Languages, language => new(StringComparer.Ordinal)
            {
                ["language"] = language.Code,
                ["proficiency"] = language.Proficiency.ToString(),
            }),
            ["workAuthorizations"] = List(profile.WorkAuthorizations, permit => new(StringComparer.Ordinal)
            {
                ["country"] = permit.CountryCode,
                ["kind"] = permit.Kind.ToString(),
                ["expiresOn"] = permit.ExpiresOn,
            }),
            ["preferredLocations"] = List(profile.PreferredLocations, place => new(StringComparer.Ordinal)
            {
                ["country"] = place.CountryCode,
                ["city"] = place.CityName,
                ["willRelocate"] = place.WillRelocate,
            }),
            ["portfolio"] = List(profile.Portfolio, item => new(StringComparer.Ordinal)
            {
                ["label"] = item.Label,
                ["url"] = item.Url,
                ["description"] = item.Description,
                ["mediaId"] = item.MediaId,
            }),
            ["createdAt"] = profile.CreatedAt,
            ["deletedAt"] = profile.DeletedAt,
        };

    private static Dictionary<string, object?> ResumeRecord(Resume resume) =>
        new(StringComparer.Ordinal)
        {
            ["label"] = resume.Label,
            ["fileName"] = resume.FileName,
            ["contentType"] = resume.ContentType,
            ["sizeBytes"] = resume.SizeInBytes,
            ["isDefault"] = resume.IsDefault,
            ["mediaId"] = resume.MediaId,
            ["addedAt"] = resume.CreatedAt,
            ["deletedAt"] = resume.DeletedAt,
        };

    private static Dictionary<string, object?> Application(JobApplication application, JobNames names) =>
        new(StringComparer.Ordinal)
        {
            ["applicationId"] = application.Id.Value,
            ["job"] = names.JobOf(application.PostingId),
            ["employer"] = names.EmployerOf(application.PostingId),
            ["status"] = application.Status.ToString(),
            ["coverLetter"] = application.CoverLetter,
            ["answers"] = List(application.Answers, answer => new(StringComparer.Ordinal)
            {
                ["question"] = answer.QuestionText,
                ["answer"] = answer.Answer,
            }),
            ["attachments"] = List(application.Attachments, attachment => new(StringComparer.Ordinal)
            {
                ["kind"] = attachment.Kind.ToString(),
                ["fileName"] = attachment.FileName,
                ["mediaId"] = attachment.MediaId,
            }),
            ["history"] = List(application.CandidateVisibleHistory, entry => new(StringComparer.Ordinal)
            {
                ["event"] = entry.Kind.ToString(),
                ["from"] = entry.FromStatus?.ToString(),
                ["to"] = entry.ToStatus?.ToString(),
                ["note"] = entry.Note,
                ["at"] = entry.OccurredAt,
            }),
            ["decisionReason"] = application.DecisionReason,
            ["submittedAt"] = application.SubmittedAt,
            ["decidedAt"] = application.DecidedAt,
            ["withdrawnAt"] = application.WithdrawnAt,
        };

    private static Dictionary<string, object?> InterviewRecord(Interview interview, JobNames names) =>
        new(StringComparer.Ordinal)
        {
            ["job"] = names.JobOf(interview.PostingId),
            ["employer"] = names.EmployerOf(interview.PostingId),
            ["round"] = interview.RoundNumber,
            ["mode"] = interview.Schedule.Mode.ToString(),
            ["scheduledAt"] = interview.Schedule.ScheduledAt,
            ["durationMinutes"] = interview.Schedule.DurationMinutes,
            ["timeZone"] = interview.Schedule.TimeZoneId,
            ["isCancelled"] = interview.IsCancelled,
            ["feedbackToYou"] = interview.CandidateFeedback,
        };

    /// <summary>One they received, or one an employer of theirs made: then without what the candidate answered.</summary>
    private static Dictionary<string, object?> Offer(JobOffer offer, JobNames names, bool received)
    {
        var record = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["job"] = names.JobOf(offer.PostingId),
            ["employer"] = names.EmployerOf(offer.PostingId),
            ["status"] = offer.Status.ToString(),
            ["salary"] = offer.Terms.SalaryAmount,
            ["currency"] = offer.Terms.CurrencyCode,
            ["period"] = offer.Terms.Period.ToString(),
            ["startDate"] = offer.Terms.StartDate,
            ["benefits"] = offer.Terms.BenefitsSummary,
            ["notes"] = offer.Terms.Notes,
            ["offeredAt"] = offer.ExtendedAt,
            ["expiresAt"] = offer.Terms.ExpiresAt,
            ["answeredAt"] = offer.AnsweredAt,
        };

        if (received)
        {
            record["answerReason"] = offer.ResponseReason;
        }
        else
        {
            record["writtenAt"] = offer.CreatedAt;
        }

        return record;
    }

    private static Dictionary<string, object?> Alert(JobAlert alert) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = alert.Name,
            ["keywords"] = alert.Criteria.Keywords,
            ["countries"] = alert.Criteria.CountryCodes,
            ["category"] = alert.Criteria.CategoryKey,
            ["skills"] = alert.Criteria.SkillKeys,
            ["workplace"] = alert.Criteria.WorkplaceType?.ToString(),
            ["jobType"] = alert.Criteria.JobType?.ToString(),
            ["minimumExperience"] = alert.Criteria.MinimumExperience?.ToString(),
            ["visaSponsorshipOnly"] = alert.Criteria.VisaSponsorshipOnly,
            ["verifiedEmployersOnly"] = alert.Criteria.VerifiedEmployersOnly,
            ["minimumSalary"] = alert.Criteria.MinimumSalary,
            ["salaryCurrency"] = alert.Criteria.SalaryCurrency,
            ["frequency"] = alert.Frequency.ToString(),
            ["isActive"] = alert.IsActive,
            ["createdAt"] = alert.CreatedAt,
            ["deletedAt"] = alert.DeletedAt,
        };

    // ── As somebody who hires ────────────────────────────────────────────────────────────────

    /// <summary>The whole of an employer they own; of one they only help run, their place in it.</summary>
    private static Dictionary<string, object?> Employer(EmployerProfile employer, UserId member)
    {
        var membership = employer.Members.First(row => row.UserId == member);

        var record = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["employerId"] = employer.Id.Value,
            ["name"] = employer.Identity.DisplayName,
            ["yourRole"] = membership.Role.ToString(),
            ["joinedAt"] = membership.JoinedAt,
        };

        if (membership.Role != EmployerMemberRole.Owner)
        {
            return record;
        }

        record["link"] = employer.Slug.Value;
        record["type"] = employer.Identity.OrganizationType.ToString();
        record["legalName"] = employer.Identity.LegalName;
        record["registrationNumber"] = employer.Identity.RegistrationNumber;
        record["size"] = employer.Identity.Size.ToString();
        record["foundedYear"] = employer.Identity.FoundedYear;
        record["country"] = employer.PrimaryCountryCode;
        record["description"] = employer.Description;
        record["tagline"] = employer.Branding.Tagline;
        record["email"] = employer.Contact.Email;
        record["phone"] = employer.Contact.Phone;
        record["website"] = employer.Contact.WebsiteUrl;
        record["careersPage"] = employer.Contact.CareersUrl;
        record["hiringRegions"] = employer.HiringRegions.Select(region => region.CountryCode).ToList();
        record["status"] = employer.Status.ToString();
        record["verification"] = employer.TrustMark.State.ToString();
        record["verificationReason"] = employer.TrustMark.Reason;
        record["verifiedAt"] = employer.TrustMark.VerifiedAt;
        record["verificationChangedAt"] = employer.TrustMark.ChangedAt;
        record["applicationsAnswered"] = employer.Responsiveness.RespondedCount;
        record["applicationsDecided"] = employer.Responsiveness.DecidedCount;
        record["offersExtended"] = employer.Responsiveness.OffersExtended;
        record["offersAccepted"] = employer.Responsiveness.OffersAccepted;
        record["createdAt"] = employer.CreatedAt;
        record["deletedAt"] = employer.DeletedAt;

        return record;
    }

    /// <summary>A seat they had at an interview, and what they were called in it. Never who was interviewed.</summary>
    private static Dictionary<string, object?> InterviewHeld(Interview interview, UserId member, JobNames names)
    {
        var seat = interview.Participants.First(row => row.UserId == member);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["job"] = names.JobOf(interview.PostingId),
            ["employer"] = names.EmployerOf(interview.PostingId),
            ["round"] = interview.RoundNumber,
            ["mode"] = interview.Schedule.Mode.ToString(),
            ["scheduledAt"] = interview.Schedule.ScheduledAt,
            ["durationMinutes"] = interview.Schedule.DurationMinutes,
            ["timeZone"] = interview.Schedule.TimeZoneId,
            ["isCancelled"] = interview.IsCancelled,
            ["yourName"] = seat.Name,
            ["yourRole"] = seat.Role,
        };
    }

    private static Dictionary<string, object?> Posting(JobPosting posting, JobNames names, bool ownsTheEmployer) =>
        new(StringComparer.Ordinal)
        {
            ["jobId"] = posting.Id.Value,
            ["title"] = posting.Title.Value,
            ["employer"] = names.EmployerOf(posting.Id),
            ["link"] = posting.Slug.Value,
            ["summary"] = posting.Description.Summary,
            ["description"] = posting.Description.Body,
            ["status"] = posting.Status.ToString(),

            // What became of its check is the owner's to have: the reviewer's sentence is often about them.
            ["verification"] = ownsTheEmployer ? posting.TrustMark.State.ToString() : null,
            ["verificationReason"] = ownsTheEmployer ? posting.TrustMark.Reason : null,
            ["verifiedAt"] = ownsTheEmployer ? posting.TrustMark.VerifiedAt : null,
            ["verificationChangedAt"] = ownsTheEmployer ? posting.TrustMark.ChangedAt : null,
            ["category"] = posting.CategoryKey,
            ["jobType"] = posting.JobType.ToString(),
            ["experienceLevel"] = posting.ExperienceLevel.ToString(),
            ["workplace"] = posting.WorkArrangement.WorkplaceType.ToString(),
            ["remotePolicy"] = posting.WorkArrangement.RemotePolicy,
            ["country"] = posting.Location.CountryCode,
            ["region"] = posting.Location.RegionName,
            ["city"] = posting.Location.CityName,
            ["latitude"] = posting.Latitude,
            ["longitude"] = posting.Longitude,
            ["salaryFrom"] = posting.Salary.Minimum,
            ["salaryTo"] = posting.Salary.Maximum,
            ["salaryCurrency"] = posting.Salary.CurrencyCode,
            ["salaryPeriod"] = posting.Salary.Period?.ToString(),
            ["vacancies"] = posting.VacancyCount,
            ["filled"] = posting.FilledCount,
            ["responsibilities"] = posting.Responsibilities.Select(line => line.Text).ToList(),
            ["requirements"] = posting.Requirements.Select(line => line.Text).ToList(),
            ["benefits"] = posting.Benefits.Select(line => line.Text).ToList(),
            ["skills"] = posting.Skills.Select(skill => skill.DisplayName).ToList(),
            ["tags"] = posting.Tags.Select(tag => tag.Slug).ToList(),
            ["questions"] = posting.ScreeningQuestions.Select(question => question.Text).ToList(),
            ["views"] = posting.Engagement.ViewCount,
            ["applications"] = posting.Engagement.ApplicationCount,
            ["saves"] = posting.Engagement.SaveCount,
            ["shares"] = posting.Engagement.ShareCount,
            ["createdAt"] = posting.CreatedAt,
            ["publishedAt"] = posting.PublishedAt,
            ["closingAt"] = posting.ClosingAt,
            ["closedAt"] = posting.ClosedAt,
            ["deletedAt"] = posting.DeletedAt,
        };

    private static List<Dictionary<string, object?>> List<T>(
        IEnumerable<T> rows, Func<T, Dictionary<string, object?>> record) =>
        rows.Select(record).ToList();

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(JobsPrivacy.Module, dataSet, [.. records]);

    private static ExportSection Withheld(string dataSet, string reason) =>
        ExportSection.Withheld(JobsPrivacy.Module, dataSet, reason);
}
