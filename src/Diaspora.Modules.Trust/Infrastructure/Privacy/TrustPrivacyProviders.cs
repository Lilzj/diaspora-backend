using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Trust.Application.Mapping;
using Diaspora.Modules.Trust.Application.Moderation;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Trust.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class TrustPrivacy
{
    public const string Module = TrustModuleMetadata.Name;

    // Gone: what was checked about them, and what it added up to.
    public const string ChecksDataSet = "verifications about you";
    public const string UngrantedChecksDataSet =
        "verifications of organisations, businesses and listings that were never granted";
    public const string DocumentsDataSet = "documents and selfies you sent to be verified";
    public const string BadgesDataSet = "badges";
    public const string CountriesDataSet = "country standings";
    public const string ReputationDataSet = "reputation";
    public const string ReputationHistoryDataSet = "reputation history";
    public const string TimelineDataSet = "trust timeline";
    public const string AppealFilesDataSet = "files you attached to appeals";
    public const string ConfirmationsReceivedDataSet = "confirmations of what you wrote";

    /// <summary>Gone too, unless it records a finding against them.</summary>
    public const string ProfileDataSet = "trust profile";

    // Kept, because other people rely on it.
    public const string GrantedChecksDataSet = "verifications of organisations, businesses and listings";
    public const string ConfirmationsGivenDataSet = "confirmations you gave";
    public const string ReportsFiledDataSet = "reports you filed";
    public const string StaffDecisionsDataSet = "decisions you made as staff";

    // Kept, because a complaint may need it.
    public const string StrikesDataSet = "strikes";
    public const string CasesDataSet = "moderation of your content";
    public const string AppealsDataSet = "appeals";

    // What is cleared from the rows that stay.
    public const string CheckDetailsDataSet = "your notes and details on verifications that stay";
    public const string ConfirmationNotesDataSet = "notes on confirmations you gave";
    public const string StaffNameDataSet = "your name on decisions you made as staff";

    // Said to everybody alike.
    public const string RiskSignalsDataSet = "fraud-risk signals";
    public const string SafetyRecordsDataSet = "reports about what you published, and moderators' notes";

    // Only when an erased account is gone through again, and to nobody but the log.
    public const string CasesStillOpenDataSet = "cases about what you published that staff still have to decide";

    // In the export only.
    public const string VerificationsDataSet = "verifications";
    public const string RiskWithheldDataSet = "fraud-risk signals and score";
    public const string StaffNotesWithheldDataSet = "moderators' private notes";
    public const string AutomaticFlagsWithheldDataSet = "automatic moderation flags";
    public const string ReportsWithheldDataSet = "reports about what you published";

    public const string GrantedChecksReason =
        "They belong to what was checked, which other people may still run or rely on. What you sent with them is "
        + "deleted.";

    public const string FindingReason = "Only the finding against your account stays.";

    public const string AppealsReason = "Any appeal still open is withdrawn.";

    /// <summary>
    /// Said of a case that outlives the time for complaints because staff have not decided it. Never to the member:
    /// they learn only of cases they were told about, and nobody reads what a later run answers.
    /// </summary>
    public const string CasesStillOpenReason = "Still to be decided; deleted when the review ends.";

    public const string ConfirmationsGivenReason =
        "They count towards what other people wrote, and nobody is shown who gave them.";

    public const string ReportsFiledReason =
        "Kept word for word, for whoever is responsible for what you reported. They no longer say that it was you.";

    public const string StaffDecisionsReason =
        "Decisions made as staff belong to the record of what they are about, and stay with it.";

    public const string RiskSignalsReason =
        "Whether there are any is not shared, so that fraud checks keep working. Any there are age out, at most "
        + "30 days after they were recorded.";

    public const string SafetyRecordsReason = "Whether there are any is not shared, so that reporting stays safe.";

    public const string RiskWithheldReason =
        "Whether anything looked like fraud, and what, is not shared, so that fraud checks keep working.";

    public const string StaffNotesWithheldReason =
        "What moderators and reviewers write to each other, about content or a verification, is the safety team's "
        + "private record.";

    public const string AutomaticFlagsWithheldReason =
        "What an automatic check noticed about your content is not shared, so that the checks keep working.";

    public const string ReportsWithheldReason =
        "Who reported your content, and how often, is not shared, so that reporting stays safe.";

    /// <summary>
    /// The cases about this member's content that they were told about: hidden, removed or put back.
    /// <para>
    /// Not one where nothing was done, and not one nobody has decided. Its owner never heard of it, and learning of it
    /// here would tell them that somebody had reported them.
    /// </para>
    /// </summary>
    public static IQueryable<ModerationItem> TheirOwnerWasTold(this IQueryable<ModerationItem> cases, UserId owner) =>
        cases.Where(item => item.AuthorId == owner
            && item.CurrentOutcome != null
            && item.CurrentOutcome != ModerationOutcome.NoAction);
}

/// <summary>
/// Erases what was checked, scored and written about a member, and keeps what protects everybody else (23 Dec 2026,
/// PR 6).
/// <para>
/// <b>What was checked about them goes.</b> Every identity check with its documents and selfies, and everything the
/// checks added up to: the level, the badges, the countries, the reputation and the timeline.
/// </para>
/// <para>
/// <b>A check about something else is not theirs to take.</b> An organisation, a business or a home carries its badge
/// because of one, and whoever asked for it may be the first of several people to leave. One that was ever granted
/// keeps what it is about, its status, its dates and who decided, so it still counts and can still lapse or be
/// withdrawn. What this member sent with it goes. One that was never granted is nobody's badge, and is deleted.
/// </para>
/// <para>
/// <b>None of it is announced.</b> Seven modules act when a check is refused, withdrawn or lapses, and Notifications
/// writes to somebody. Nothing of the kind happened: the only decision was the member's, about their own account.
/// </para>
/// <para>
/// <b>What a complaint may need stays for a while</b> (<see cref="IErasureRetention.ComplaintsReason"/>): strikes, the
/// cases about their content, their appeals in words, and the bare profile of somebody who was suspended or
/// restricted. What they said about other people's content stays as well, and no longer says who said it.
/// </para>
/// <para>
/// <b>When that time is over it goes</b>, all of it: what the member was told about, and the reports and notes they were
/// not. One thing outlives it, a case that staff still have in front of them, however old it is. Unless it is about
/// something that is gone: nobody can decide that one any more, so it is over whatever it says.
/// </para>
/// <para>
/// <b>Two lines of the receipt are the same for every member</b>, whether there is anything behind them or not. The
/// export withholds fraud signals and other people's reports, and a line that appeared only for some members would
/// tell them what was withheld.
/// </para>
/// <para>
/// <b>Files go before the rows that name them, and last of all.</b> A row that went first would leave a file nobody
/// ever looks for again. Last, so that a store that cannot be reached holds up nothing but the checks themselves.
/// Trust may not ask Media, which is built on top of it, so it asks the platform (<see cref="IMemberFileEraser"/>).
/// </para>
/// </summary>
public sealed class TrustDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IEnumerable<IMemberFileEraser> _files;
    private readonly IErasureRetention _retention;
    private readonly IErasureContext _erasure;
    private readonly ModerationTargetRegistry _targets;
    private readonly IClock _clock;

    public TrustDataErasureProvider(
        DiasporaDbContext dbContext,
        IEnumerable<IMemberFileEraser> files,
        IErasureRetention retention,
        IErasureContext erasure,
        ModerationTargetRegistry targets,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _files = files;
        _retention = retention;
        _erasure = erasure;
        _targets = targets;
        _clock = clock;
    }

    public string Module => TrustPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(userId, tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(userId, tracking: true, cancellationToken);

        await WithdrawAsync(plan, cancellationToken);
        await ForgetAsync(plan, cancellationToken);
        await RemoveAsync(plan, cancellationToken);
        await RemoveWhatWasSentAsync(plan, cancellationToken);

        if (plan.KeptForComplaints is { } kept)
        {
            await RemoveWhatWasKeptAsync(plan, kept, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>
    /// The first phase: an appeal still open is withdrawn, as the member could have done themselves, so it does not
    /// wait in the staff queue for nobody. What it was made against goes back to where it stood.
    /// </summary>
    private Task WithdrawAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                plan.AppealsOpen.ForEach(appeal => appeal.Withdraw(now));
                plan.CasesUnderAppeal.ForEach(item => item.DropAppeal(now));
                plan.GrantedChecks.ForEach(check => check.DropAppeal());

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>The second phase: what stays because it is about somebody else stops naming this member.</summary>
    private Task ForgetAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                plan.CasesReported.ForEach(item => item.ForgetReporter(plan.Member));
                plan.ConfirmationsWithNotes.ForEach(confirmation => confirmation.ForgetNote());
                plan.ChecksDecided.ForEach(
                    check => check.ForgetReviewer(plan.Member, MemberProfile.ErasedDisplayName));

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// The third phase: everything the member's checks and contributions added up to. A profile that records a finding
    /// is left with that and nothing else, until the time for complaints is over.
    /// </summary>
    private Task RemoveAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                foreach (var profile in plan.Profiles)
                {
                    if (profile.RecordsAFinding && plan.KeptForComplaints is null)
                    {
                        profile.KeepOnlyTheFinding();
                    }
                    else
                    {
                        _dbContext.Set<TrustProfile>().Remove(profile);
                    }
                }

                // Its history may be thousands of rows. The database takes them with it.
                _dbContext.Set<ReputationProfile>().RemoveRange(plan.Reputations);
                _dbContext.Set<TrustEvent>().RemoveRange(plan.Timeline);
                _dbContext.Set<CommunityContribution>().RemoveRange(plan.ConfirmationsReceived);

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// The last phase of the first erasure: every file they sent, then the checks that named them. On a check that
    /// stays, and on an appeal, what named a file is cleared once the file is gone.
    /// </summary>
    private Task RemoveWhatWasSentAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                await EraseFilesAsync(plan, cancellationToken);

                _dbContext.Set<VerificationRequest>().RemoveRange([.. plan.ChecksAboutThem, .. plan.UngrantedChecks]);
                plan.GrantedChecks.ForEach(check => check.ForgetWhatWasSent());
                plan.Appeals.ForEach(appeal => appeal.ForgetEvidence());
            },
            cancellationToken);

    /// <summary>
    /// What was kept for complaints, once the time for those is over. After every file is gone, because an appeal names
    /// the files that came with it.
    /// </summary>
    private Task RemoveWhatWasKeptAsync(Plan plan, KeptForComplaints kept, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                _dbContext.Set<Strike>().RemoveRange(kept.Strikes);
                _dbContext.Set<TrustEvent>().RemoveRange(kept.StaffEntries);

                // The database takes the decisions and reports in a case with it, and the answers to an appeal.
                _dbContext.Set<ModerationItem>().RemoveRange(kept.Cases);
                _dbContext.Set<Appeal>().RemoveRange(plan.Appeals);

                return Task.CompletedTask;
            },
            cancellationToken);

    private async Task EraseFilesAsync(Plan plan, CancellationToken cancellationToken)
    {
        var files = await FilesAsync(plan, cancellationToken);

        if (files.Count == 0)
        {
            return;
        }

        // Nothing is staged yet, so what is left of the checks is exactly what the database holds.
        var eraser = _files.FirstOrDefault()
            ?? throw new InvalidOperationException(
                "Nothing on this host deletes a member's files, so their verifications were left as they are. "
                + "The Media module does it; check that it is loaded.");

        await eraser.EraseUploadedByAsync(plan.Member.Value, files, cancellationToken);
    }

    /// <summary>
    /// Every file the member sent, except one that somebody else's check names as well.
    /// <para>
    /// A reference is what a client sent. For a file Media holds, Media knows whose it is; one that nothing records
    /// says nothing about that, and a name in two members' checks is no reason to take it from the one who stays.
    /// </para>
    /// </summary>
    private async Task<IReadOnlyCollection<string>> FilesAsync(Plan plan, CancellationToken cancellationToken)
    {
        var named = plan.Checks
            .SelectMany(check => check.Documents
                .Select(document => document.StorageKey)
                .Append(check.SelfieStorageKey))
            .Concat(plan.Appeals.SelectMany(appeal => appeal.EvidenceKeys))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (named.Count == 0)
        {
            return named;
        }

        var others = Read<VerificationRequest>(tracking: false).Where(check => check.UserId != plan.Member);
        var documents = await others
            .SelectMany(check => check.Documents)
            .Where(document => named.Contains(document.StorageKey))
            .Select(document => document.StorageKey)
            .ToListAsync(cancellationToken);
        var selfies = await others
            .Where(check => check.SelfieStorageKey != null && named.Contains(check.SelfieStorageKey))
            .Select(check => check.SelfieStorageKey!)
            .ToListAsync(cancellationToken);

        return named.Except([.. documents, .. selfies], StringComparer.Ordinal).ToList();
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(Guid userId, bool tracking, CancellationToken cancellationToken)
    {
        var member = UserId.From(userId);

        var checks = await Read<VerificationRequest>(tracking)
            .AsSplitQuery()
            .Include(check => check.Documents)
            .Include(check => check.Reviews)
            .Where(check => check.UserId == member)
            .ToListAsync(cancellationToken);
        var aboutSomethingElse = checks.Where(check => check.SubjectType is not null).ToList();
        var granted = aboutSomethingElse.Where(check => check.WasEverGranted).ToList();

        var appeals = await Read<Appeal>(tracking)
            .Where(appeal => appeal.UserId == member)
            .ToListAsync(cancellationToken);
        var profiles = await Read<TrustProfile>(tracking)
            .AsSplitQuery()
            .Include(profile => profile.Badges)
            .Include(profile => profile.Countries)
            .Where(profile => profile.UserId == member)
            .ToListAsync(cancellationToken);
        var reported = await Read<ModerationItem>(tracking)
            .Include(item => item.Reports)
            .Where(item => item.Reports.Any(report => report.ReporterId == member))
            .ToListAsync(cancellationToken);
        var confirmed = await Read<CommunityContribution>(tracking)
            .Where(confirmation => confirmation.ConfirmedByUserId == member && confirmation.AuthorUserId != member)
            .ToListAsync(cancellationToken);
        var decided = await Read<VerificationRequest>(tracking)
            .Include(check => check.Reviews)
            .Where(check => check.UserId != member && check.Reviews.Any(review =>
                review.ReviewerId == member
                && review.DecidedByName != null
                && review.DecidedByName != MemberProfile.ErasedDisplayName))
            .ToListAsync(cancellationToken);

        return new Plan
        {
            Member = member,
            Checks = checks,
            ChecksAboutThem = checks.Except(aboutSomethingElse).ToList(),
            UngrantedChecks = aboutSomethingElse.Except(granted).ToList(),
            GrantedChecks = granted,
            GrantedWithDetails = granted.Count(check => check.HoldsWhatWasSent),
            Documents = checks.Sum(check => check.Documents.Count + (check.SelfieStorageKey is null ? 0 : 1)),
            Profiles = profiles,
            RecordsAFinding = profiles.Exists(profile => profile.RecordsAFinding),
            Badges = profiles.Sum(profile => profile.Badges.Count),
            Countries = profiles.Sum(profile => profile.Countries.Count),
            Reputations = await Read<ReputationProfile>(tracking)
                .Where(reputation => reputation.UserId == member)
                .ToListAsync(cancellationToken),
            ReputationHistory = await Read<ReputationProfile>(tracking: false)
                .Where(reputation => reputation.UserId == member)
                .SelectMany(reputation => reputation.Events)
                .CountAsync(cancellationToken),
            Timeline = await Read<TrustEvent>(tracking)
                .Where(entry => entry.UserId == member && entry.IsMemberVisible)
                .ToListAsync(cancellationToken),
            Appeals = appeals,
            AppealsOpen = appeals.Where(appeal => appeal.IsOpen).ToList(),
            AppealFiles = appeals.Sum(appeal => appeal.EvidenceKeys.Count),
            Strikes = await Read<Strike>(tracking: false)
                .CountAsync(strike => strike.MemberId == member, cancellationToken),
            Cases = await Read<ModerationItem>(tracking: false)
                .TheirOwnerWasTold(member)
                .CountAsync(cancellationToken),
            CasesUnderAppeal = await Read<ModerationItem>(tracking)
                .Where(item => item.AuthorId == member && item.Status == ModerationQueueStatus.Appealed)
                .ToListAsync(cancellationToken),
            CasesReported = reported,
            ReportsFiled = reported.Sum(item => item.Reports.Count(report => report.ReporterId == member)),
            ConfirmationsGiven = confirmed.Count,
            ConfirmationsWithNotes = confirmed.Where(confirmation => confirmation.Note is not null).ToList(),
            ConfirmationsReceived = await Read<CommunityContribution>(tracking)
                .Where(confirmation => confirmation.AuthorUserId == member)
                .ToListAsync(cancellationToken),
            ChecksDecided = decided,
            NamesOnDecisions = decided.Sum(check => check.Reviews.Count(review =>
                review.ReviewerId == member
                && review.DecidedByName is not null
                && review.DecidedByName != MemberProfile.ErasedDisplayName)),
            KeptForComplaints = _erasure.IsComplaintsPeriodOver(userId)
                ? await KeptForComplaintsAsync(member, cancellationToken)
                : null,
            StaffDecisions =
                await Read<VerificationReview>(tracking: false)
                    .CountAsync(review => review.ReviewerId == member, cancellationToken)
                + await Read<AppealReview>(tracking: false)
                    .CountAsync(review => review.ReviewerId == member, cancellationToken)
                + await Read<ModerationDecision>(tracking: false)
                    .CountAsync(decision => decision.ModeratorId == member, cancellationToken)
                + await Read<ModerationItem>(tracking: false)
                    .CountAsync(item => item.OpenedById == member, cancellationToken)
        };
    }

    /// <summary>
    /// What the time for complaints has run out for. Read apart from what the member was told about, because this is
    /// all of it: their receipt said of reports and notes that there may be some, and that they go as well.
    /// </summary>
    private async Task<KeptForComplaints> KeptForComplaintsAsync(UserId member, CancellationToken cancellationToken)
    {
        var cases = await Read<ModerationItem>(tracking: true)
            .Where(item => item.AuthorId == member)
            .ToListAsync(cancellationToken);
        var queued = await Read<ModerationItem>(tracking: false)
            .Where(item => item.AuthorId == member)
            .InQueue()
            .Select(item => item.Id)
            .ToListAsync(cancellationToken);
        var waiting = new List<ModerationItem>();

        foreach (var item in cases.Where(item => queued.Contains(item.Id)))
        {
            if (await CanStillBeDecidedAsync(item, cancellationToken))
            {
                waiting.Add(item);
            }
        }

        return new KeptForComplaints(
            await Read<Strike>(tracking: true)
                .Where(strike => strike.MemberId == member)
                .ToListAsync(cancellationToken),
            await Read<TrustEvent>(tracking: true)
                .Where(entry => entry.UserId == member && !entry.IsMemberVisible)
                .ToListAsync(cancellationToken),
            cases.Except(waiting).ToList(),
            waiting.Count);
    }

    /// <summary>
    /// Whether what a case is about is still there. A decision on something that is gone is refused, so a case about it
    /// would stay in front of staff for ever, and keep this account on the list of those to come back to.
    /// </summary>
    private async Task<bool> CanStillBeDecidedAsync(ModerationItem item, CancellationToken cancellationToken) =>
        _targets.Find(item.TargetType) is { } target
        && Guid.TryParse(item.ContentId, out var contentId)
        && await target.DescribeAsync(contentId, cancellationToken) is not null;

    /// <summary>
    /// Every row of one kind. Nothing in this module is soft-deletable, and the day something is, it counts.
    /// </summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(TrustPrivacy.ChecksDataSet, plan.ChecksAboutThem.Count),
        Deleted(TrustPrivacy.UngrantedChecksDataSet, plan.UngrantedChecks.Count),
        Retained(TrustPrivacy.GrantedChecksDataSet, plan.GrantedChecks.Count, TrustPrivacy.GrantedChecksReason),
        Anonymized(TrustPrivacy.CheckDetailsDataSet, plan.GrantedWithDetails),
        Deleted(TrustPrivacy.DocumentsDataSet, plan.Documents),
        plan.RecordsAFinding
            ? ForComplaints(plan, TrustPrivacy.ProfileDataSet, plan.Profiles.Count, TrustPrivacy.FindingReason)
            : Deleted(TrustPrivacy.ProfileDataSet, plan.Profiles.Count),
        Deleted(TrustPrivacy.BadgesDataSet, plan.Badges),
        Deleted(TrustPrivacy.CountriesDataSet, plan.Countries),
        Deleted(TrustPrivacy.ReputationDataSet, plan.Reputations.Count),
        Deleted(TrustPrivacy.ReputationHistoryDataSet, plan.ReputationHistory),
        Deleted(TrustPrivacy.TimelineDataSet, plan.Timeline.Count),
        ForComplaints(plan, TrustPrivacy.StrikesDataSet, plan.Strikes),
        ForComplaints(plan, TrustPrivacy.CasesDataSet, plan.KeptForComplaints?.Cases.Count ?? plan.Cases),
        ForComplaints(plan, TrustPrivacy.AppealsDataSet, plan.Appeals.Count, TrustPrivacy.AppealsReason),
        Deleted(TrustPrivacy.AppealFilesDataSet, plan.AppealFiles),
        Retained(TrustPrivacy.ReportsFiledDataSet, plan.ReportsFiled, TrustPrivacy.ReportsFiledReason),
        Retained(
            TrustPrivacy.ConfirmationsGivenDataSet, plan.ConfirmationsGiven, TrustPrivacy.ConfirmationsGivenReason),
        Anonymized(TrustPrivacy.ConfirmationNotesDataSet, plan.ConfirmationsWithNotes.Count),
        Deleted(TrustPrivacy.ConfirmationsReceivedDataSet, plan.ConfirmationsReceived.Count),
        Anonymized(TrustPrivacy.StaffNameDataSet, plan.NamesOnDecisions),
        Retained(TrustPrivacy.StaffDecisionsDataSet, plan.StaffDecisions, TrustPrivacy.StaffDecisionsReason),
        ForEverybodyAlike(TrustPrivacy.RiskSignalsDataSet, TrustPrivacy.RiskSignalsReason),
        .. SafetyRecords(plan),
    ];

    /// <summary>
    /// The reports and notes they were not told about: one line for everybody alike, and no line about a case that is
    /// still open. Only when the time for complaints is over does it say what became of them, to nobody but the log.
    /// </summary>
    private IReadOnlyList<ErasureResult> SafetyRecords(Plan plan) =>
        plan.KeptForComplaints is { } kept
            ?
            [
                Deleted(TrustPrivacy.SafetyRecordsDataSet, kept.StaffEntries.Count),
                KeptUntil.ReviewEnds(
                    TrustPrivacy.Module,
                    TrustPrivacy.CasesStillOpenDataSet,
                    kept.CasesStillOpen,
                    TrustPrivacy.CasesStillOpenReason),
            ]
            :
            [
                KeptUntil.ComplaintsPeriodEndsForEverybody(
                    _retention,
                    TrustPrivacy.Module,
                    TrustPrivacy.SafetyRecordsDataSet,
                    TrustPrivacy.SafetyRecordsReason),
            ];

    /// <summary>Kept because a complaint may need it, and deleted once that time is over.</summary>
    private ErasureResult ForComplaints(Plan plan, string dataSet, int count, string? first = null) =>
        plan.KeptForComplaints is null
            ? KeptUntil.ComplaintsPeriodEnds(_retention, TrustPrivacy.Module, dataSet, count, first)
            : Deleted(dataSet, count);

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(TrustPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(TrustPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(TrustPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(TrustPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>
    /// Kept if there is any, and never how much. "Nothing held" for one member would say "something held" to the next.
    /// </summary>
    private static ErasureResult ForEverybodyAlike(string dataSet, string reason) =>
        new(TrustPrivacy.Module, dataSet, ErasureOutcome.Retained, RecordsAffected: 0, reason);

    /// <summary>
    /// What one erasure of this member will do, read once. What a phase takes out of a row is counted here, before it
    /// does.
    /// </summary>
    private sealed class Plan
    {
        public required UserId Member { get; init; }

        /// <summary>Every check they asked for, whatever it was about.</summary>
        public required List<VerificationRequest> Checks { get; init; }

        public required List<VerificationRequest> ChecksAboutThem { get; init; }

        /// <summary>About an organisation, a business or a listing, and nobody's badge.</summary>
        public required List<VerificationRequest> UngrantedChecks { get; init; }

        /// <summary>About the same, and granted at some time, whatever became of it since.</summary>
        public required List<VerificationRequest> GrantedChecks { get; init; }

        public required int GrantedWithDetails { get; init; }

        /// <summary>Documents and selfies over all their checks, those that stay included.</summary>
        public required int Documents { get; init; }

        public required List<TrustProfile> Profiles { get; init; }

        public required bool RecordsAFinding { get; init; }

        public required int Badges { get; init; }

        public required int Countries { get; init; }

        public required List<ReputationProfile> Reputations { get; init; }

        public required int ReputationHistory { get; init; }

        /// <summary>What they could read of it. What staff wrote for each other stays.</summary>
        public required List<TrustEvent> Timeline { get; init; }

        public required List<Appeal> Appeals { get; init; }

        public required List<Appeal> AppealsOpen { get; init; }

        public required int AppealFiles { get; init; }

        public required int Strikes { get; init; }

        /// <summary>The ones they were told about.</summary>
        public required int Cases { get; init; }

        public required List<ModerationItem> CasesUnderAppeal { get; init; }

        /// <summary>Cases about other people's content that hold a report of theirs.</summary>
        public required List<ModerationItem> CasesReported { get; init; }

        public required int ReportsFiled { get; init; }

        public required int ConfirmationsGiven { get; init; }

        public required List<CommunityContribution> ConfirmationsWithNotes { get; init; }

        public required List<CommunityContribution> ConfirmationsReceived { get; init; }

        /// <summary>Other members' checks they decided as staff, while a decision there carries their name.</summary>
        public required List<VerificationRequest> ChecksDecided { get; init; }

        public required int NamesOnDecisions { get; init; }

        public required int StaffDecisions { get; init; }

        /// <summary>What goes besides, when the time for complaints is over. Null until then.</summary>
        public required KeptForComplaints? KeptForComplaints { get; init; }
    }

    /// <param name="Strikes">All of them.</param>
    /// <param name="StaffEntries">What staff wrote for each other on the member's timeline.</param>
    /// <param name="Cases">Everything about their content that is decided, or that nobody can decide any more.</param>
    /// <param name="CasesStillOpen">How many staff still have in front of them. Those stay.</param>
    private sealed record KeptForComplaints(
        List<Strike> Strikes, List<TrustEvent> StaffEntries, List<ModerationItem> Cases, int CasesStillOpen);
}

/// <summary>
/// Everything Trust holds about a member that they may read, as they would be shown it (23 Dec 2026, PR 6).
/// <para>
/// <b>Whatever an erasure clears is here</b>, so nobody deletes an account and learns afterwards what went with it. The
/// one exception is a member of staff's name on the decisions they made, which is the name their account gives.
/// </para>
/// <para>
/// <b>Never who decided, and never whose report it was.</b> A decision on a check says "Compliance team" or names the
/// rule, as the member's own screen does. A document is given by what it says and by the file it is among their
/// uploads, not by where it is stored.
/// </para>
/// <para>
/// <b>What is withheld is always named</b>, whether there is any or not. A section that appeared only when there was
/// something to withhold would tell the member the very thing it withholds.
/// </para>
/// </summary>
public sealed class TrustDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public TrustDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => TrustPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        return
        [
            .. await StandingAsync(member, cancellationToken),
            .. await ChecksAsync(member, cancellationToken),
            .. await SafetyAsync(member, cancellationToken),
            .. await AboutOthersAsync(member, cancellationToken),
            ExportSection.Withheld(
                TrustPrivacy.Module, TrustPrivacy.RiskWithheldDataSet, TrustPrivacy.RiskWithheldReason),
            ExportSection.Withheld(
                TrustPrivacy.Module, TrustPrivacy.StaffNotesWithheldDataSet, TrustPrivacy.StaffNotesWithheldReason),
            ExportSection.Withheld(
                TrustPrivacy.Module,
                TrustPrivacy.AutomaticFlagsWithheldDataSet,
                TrustPrivacy.AutomaticFlagsWithheldReason),
            ExportSection.Withheld(
                TrustPrivacy.Module, TrustPrivacy.ReportsWithheldDataSet, TrustPrivacy.ReportsWithheldReason),
        ];
    }

    /// <summary>Where they stand, and how they got there.</summary>
    private async Task<IReadOnlyList<ExportSection>> StandingAsync(UserId member, CancellationToken cancellationToken)
    {
        var profiles = await Rows<TrustProfile>()
            .AsSplitQuery()
            .Include(profile => profile.Badges)
            .Include(profile => profile.Countries)
            .Where(profile => profile.UserId == member)
            .ToListAsync(cancellationToken);
        var reputations = await Rows<ReputationProfile>()
            .Where(reputation => reputation.UserId == member)
            .ToListAsync(cancellationToken);
        var history = await Rows<ReputationProfile>()
            .Where(reputation => reputation.UserId == member)
            .SelectMany(reputation => reputation.Events)
            .OrderBy(entry => entry.CreatedAt)
            .ToListAsync(cancellationToken);
        var timeline = await Rows<TrustEvent>()
            .Where(entry => entry.UserId == member && entry.IsMemberVisible)
            .OrderBy(entry => entry.OccurredAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                TrustPrivacy.ProfileDataSet,
                profiles.Select(profile => Record(
                    ("level", profile.Tier.ToString()),
                    ("levelChangedAt", profile.TierChangedAt),
                    ("verified", profile.Grants.Select(type => type.ToString()).Order(StringComparer.Ordinal).ToList()),
                    ("health", profile.Health.ToString()),
                    ("healthReasons", profile.HealthReasons),
                    ("violations", profile.ViolationCount),
                    ("warnings", profile.WarningCount),
                    ("openAppeals", profile.ActiveAppealCount),
                    ("upheldSpamReports", profile.SpamReportCount),
                    ("joinedAt", profile.JoinedAt)))),
            Section(
                TrustPrivacy.BadgesDataSet,
                profiles
                    .SelectMany(profile => profile.Badges)
                    .OrderBy(badge => badge.AwardedAt)
                    .Select(badge => Record(
                        ("badge", BadgeLabels.For(badge.Badge, badge.CountryCode)),
                        ("country", badge.CountryCode),
                        ("isActive", badge.IsActive),
                        ("awardedAt", badge.AwardedAt),
                        ("takenBackAt", badge.RevokedAt),
                        ("takenBackBecause", badge.RevokedReason)))),
            Section(
                TrustPrivacy.CountriesDataSet,
                profiles
                    .SelectMany(profile => profile.Countries)
                    .OrderBy(standing => standing.CountryCode, StringComparer.Ordinal)
                    .Select(standing => Record(
                        ("country", standing.CountryCode),
                        ("name", CountryCatalog.NameFor(standing.CountryCode)),
                        ("points", standing.Points),
                        ("level", standing.Level.ToString()),
                        ("isVerified", standing.IsVerified),
                        ("role", standing.Role),
                        ("arrivedOn", standing.ArrivedOn),
                        ("departedOn", standing.DepartedOn),
                        ("updatedAt", standing.UpdatedAt)))),
            Section(TrustPrivacy.ReputationDataSet, reputations.Select(Reputation)),
            Section(
                TrustPrivacy.ReputationHistoryDataSet,
                history.Select(entry => Record(
                    ("for", entry.ActionType),
                    ("dimension", entry.Dimension.ToString()),
                    ("points", entry.Points),
                    ("counted", entry.AppliedPoints),
                    ("isTakenBack", entry.IsReversal),
                    ("source", entry.SourceType),
                    ("country", entry.CountryCode),
                    ("description", entry.Description),
                    ("at", entry.CreatedAt)))),
            Section(
                TrustPrivacy.TimelineDataSet,
                timeline.Select(entry => Record(
                    ("type", entry.Type),
                    ("title", entry.Label),
                    ("description", entry.Description),
                    ("country", entry.CountryCode),
                    ("at", entry.OccurredAt)))),
        ];
    }

    /// <summary>Every check they asked for, with what they sent and what was decided.</summary>
    private async Task<IReadOnlyList<ExportSection>> ChecksAsync(UserId member, CancellationToken cancellationToken)
    {
        var checks = await Rows<VerificationRequest>()
            .AsSplitQuery()
            .Include(check => check.Documents)
            .Include(check => check.Reviews)
            .Where(check => check.UserId == member)
            .OrderBy(check => check.SubmittedAt)
            .ToListAsync(cancellationToken);

        return [Section(TrustPrivacy.VerificationsDataSet, checks.Select(Check))];
    }

    /// <summary>What was decided about what they published, and what they said to it.</summary>
    private async Task<IReadOnlyList<ExportSection>> SafetyAsync(UserId member, CancellationToken cancellationToken)
    {
        var strikes = await Rows<Strike>()
            .Where(strike => strike.MemberId == member)
            .OrderBy(strike => strike.IssuedAt)
            .ToListAsync(cancellationToken);
        var cases = await Rows<ModerationItem>()
            .Include(item => item.Decisions)
            .TheirOwnerWasTold(member)
            .OrderBy(item => item.CreatedAt)
            .ToListAsync(cancellationToken);
        var appeals = await Rows<Appeal>()
            .Include(appeal => appeal.Reviews)
            .Where(appeal => appeal.UserId == member)
            .OrderBy(appeal => appeal.SubmittedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                TrustPrivacy.StrikesDataSet,
                strikes.Select(strike => Record(
                    ("caseId", strike.CaseId.Value),
                    ("area", strike.Area),
                    ("level", strike.Level.ToString()),
                    ("issuedAt", strike.IssuedAt),
                    ("expiresAt", strike.ExpiresAt),
                    ("cannotPostUntil", strike.BlockedUntil),
                    ("takenBackAt", strike.RevokedAt),
                    ("takenBackBecause", strike.RevokedReason)))),
            Section(TrustPrivacy.CasesDataSet, cases.Select(Case)),
            Section(
                TrustPrivacy.AppealsDataSet,
                appeals.Select(appeal => Record(
                    ("appealId", appeal.Id.Value),
                    ("type", appeal.Type.ToString()),
                    ("about", appeal.TargetId),
                    ("reason", appeal.Reason),
                    ("isCorrectionRequest", appeal.IsCorrectionRequest),
                    ("status", appeal.Status.ToString()),
                    ("answer", appeal.Explanation),
                    ("files", appeal.EvidenceKeys.Select(Upload).ToList()),
                    ("decisions", appeal.Reviews
                        .OrderBy(review => review.ReviewedAt)
                        .Select(review => Record(
                            ("from", review.FromStatus.ToString()),
                            ("to", review.ToStatus.ToString()),
                            ("note", review.Notes),
                            ("at", review.ReviewedAt)))
                        .ToList()),
                    ("submittedAt", appeal.SubmittedAt),
                    ("resolvedAt", appeal.ResolvedAt)))),
        ];
    }

    /// <summary>What they reported and confirmed, and that what they wrote was confirmed: never by whom.</summary>
    private async Task<IReadOnlyList<ExportSection>> AboutOthersAsync(
        UserId member, CancellationToken cancellationToken)
    {
        var reports = await Rows<ModerationItem>()
            .SelectMany(
                item => item.Reports,
                (item, report) => new { item.TargetType, item.ContentType, item.ContentId, Report = report })
            .Where(filed => filed.Report.ReporterId == member)
            .OrderBy(filed => filed.Report.FiledAt)
            .ToListAsync(cancellationToken);
        var confirmations = await Rows<CommunityContribution>()
            .Where(confirmation => confirmation.ConfirmedByUserId == member || confirmation.AuthorUserId == member)
            .OrderBy(confirmation => confirmation.ConfirmedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                TrustPrivacy.ReportsFiledDataSet,
                reports.Select(filed => Record(
                    ("what", filed.TargetType ?? filed.ContentType.ToString()),
                    ("contentId", filed.ContentId),
                    ("reason", filed.Report.ModuleReason),
                    ("comment", filed.Report.Detail),
                    ("filedAt", filed.Report.FiledAt)))),
            Section(
                TrustPrivacy.ConfirmationsGivenDataSet,
                confirmations
                    .Where(confirmation => confirmation.AuthorUserId != member)
                    .Select(confirmation => Record(
                        ("what", confirmation.TargetType),
                        ("contentId", confirmation.TargetId),
                        ("country", confirmation.CountryCode),
                        ("note", confirmation.Note),
                        ("at", confirmation.ConfirmedAt)))),
            Section(
                TrustPrivacy.ConfirmationsReceivedDataSet,
                confirmations
                    .Where(confirmation => confirmation.AuthorUserId == member)
                    .Select(confirmation => Record(
                        ("what", confirmation.TargetType),
                        ("contentId", confirmation.TargetId),
                        ("country", confirmation.CountryCode),
                        ("at", confirmation.ConfirmedAt)))),
        ];
    }

    private static Dictionary<string, object?> Reputation(ReputationProfile reputation) =>
        Record(
            ("score", reputation.CombinedScore),
            ("contribution", reputation.ContributionScore),
            ("verification", reputation.VerificationScore),
            ("trust", reputation.TrustScore),
            ("level", reputation.Level.ToString()),
            ("levelChangedAt", reputation.LevelChangedAt),
            ("guidesPublished", reputation.GuidesPublished),
            ("guidesApproved", reputation.GuidesApproved),
            ("guidesUpdated", reputation.GuidesUpdated),
            ("updatesPublished", reputation.UpdatesPublished),
            ("updatesVerified", reputation.UpdatesVerified),
            ("commentsWritten", reputation.CommentsWritten),
            ("phoneVerified", reputation.PhoneVerified),
            ("emailVerified", reputation.EmailVerified),
            ("governmentIdVerified", reputation.GovernmentIdVerified),
            ("profilePhotoAdded", reputation.ProfilePhotoAdded),
            ("profileCompleted", reputation.ProfileCompleted),
            ("providerVerified", reputation.ProviderVerified),
            ("countriesVerified", reputation.CountryVerificationsCount),
            ("helpfulVotes", reputation.HelpfulVotesReceived),
            ("confirmations", reputation.CommunityConfirmationsReceived),
            ("violations", reputation.ViolationCount),
            ("reportsResolved", reputation.ReportsResolved),
            ("noViolationSince", reputation.NoViolationSince),
            ("updatedAt", reputation.LastCalculatedAt));

    /// <summary>
    /// One check, with whatever is still on it. What the member sent goes with their account, wherever the check stays.
    /// <para>
    /// The comment on a document is theirs when it was refused, and says why. On one that was accepted it is the
    /// reviewer's own note on the decision, which is withheld wherever else it is kept.
    /// </para>
    /// <para>
    /// The notes in the history are the reviewers', and withheld, except where the member answered one of them
    /// (23 Dec 2026): those are the member's own words.
    /// </para>
    /// </summary>
    private static Dictionary<string, object?> Check(VerificationRequest check) =>
        Record(
            ("verificationId", check.Id.Value),
            ("type", check.Type.ToString()),
            ("about", check.SubjectType),
            ("aboutId", check.SubjectId),
            ("name", check.SubjectName),
            ("status", check.Status.ToString()),
            ("nationality", check.Nationality),
            ("residenceCountry", check.ResidenceCountry),
            ("targetCountry", check.TargetCountry),
            ("arrivedOn", check.ArrivalDate),
            ("expertise", check.ExpertiseAreas.ToList()),
            ("notes", check.SupportingNotes),
            ("details", check.SubmissionMetadata),
            ("selfie", check.SelfieStorageKey is null ? null : Upload(check.SelfieStorageKey)),
            ("documents", check.Documents
                .OrderBy(document => document.UploadedAt)
                .Select(document => Record(
                    ("type", document.DocumentType.ToString()),
                    ("status", document.Status.ToString()),
                    ("mediaId", document.MediaId ?? MediaIdOf(document.StorageKey)),
                    ("fileName", document.OriginalFileName),
                    ("contentType", document.ContentType),
                    ("sizeInBytes", document.SizeInBytes),
                    ("number", document.DocumentNumber),
                    ("issuingCountry", document.IssuingCountry),
                    ("issuedOn", document.IssuedOn),
                    ("expiresOn", document.ExpiresOn),
                    ("version", document.Version),
                    ("comment", document.Status is VerificationDocumentStatus.Rejected
                        ? document.ReviewComment
                        : null),
                    ("uploadedAt", document.UploadedAt),
                    ("reviewedAt", document.ReviewedAt)))
                .ToList()),
            ("rejectionReason", check.RejectionReason?.ToString()),
            ("rejectionDetails", check.RejectionDetails),
            ("decisions", check.Reviews
                .OrderBy(review => review.DecidedAt)
                .Select(review => (Step: review.ToResponse(forStaff: false), Said: review.IsAnswer ? review.Notes : null))
                .Select(review => Record(
                    ("by", review.Step.DecidedBy),
                    ("from", review.Step.FromStatus),
                    ("to", review.Step.ToStatus),
                    ("reason", review.Step.RejectionReason),
                    ("youWrote", review.Said),
                    ("at", review.Step.DecidedAt)))
                .ToList()),
            ("submittedAt", check.SubmittedAt),
            ("reviewedAt", check.ReviewedAt),
            ("expiresAt", check.ExpiresAt));

    /// <summary>
    /// One case, as its owner reads it: the decision in force, its reason, and the note written for them. A removal
    /// that waits for a second member of staff is not in force, and the note on it is not theirs to read yet.
    /// </summary>
    private static Dictionary<string, object?> Case(ModerationItem item)
    {
        var inForce = item.Decisions
            .Where(decision => decision.Kind is not ModerationDecisionKind.Proposal)
            .OrderByDescending(decision => decision.DecidedAt)
            .FirstOrDefault();
        var code = inForce?.ReasonCode ?? item.ReasonCode;

        return Record(
            ("caseId", item.Id.Value),
            ("what", item.TargetType ?? item.ContentType.ToString()),
            ("contentId", item.ContentId),
            ("title", item.Title),
            ("outcome", item.CurrentOutcome?.ToString()),
            ("reason", code is { } known ? ModerationReasons.Label(known) : null),
            ("note", inForce?.Kind is ModerationDecisionKind.Confirmation ? item.ProposedNote : inForce?.Reason),
            ("decidedAt", inForce?.DecidedAt),
            ("hiddenAutomatically", item.HiddenAutomatically),
            ("removalPending", item.SecondReview is SecondReviewKind.RemovalProposal),
            ("appealBy", item.AppealDeadline),
            ("reviewRequestedAt", item.ReviewRequestedAt));
    }

    /// <summary>A file by what it is among their uploads. Where it is stored is never shown.</summary>
    private static Dictionary<string, object?> Upload(string storageKey) =>
        Record(("mediaId", MediaIdOf(storageKey)));

    /// <summary>
    /// The upload a reference names, with or without its prefix. Null for a file stored without being recorded.
    /// </summary>
    private static Guid? MediaIdOf(string storageKey) =>
        Guid.TryParse(storageKey[(storageKey.LastIndexOf(':') + 1)..], out var mediaId) ? mediaId : null;

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    private static ExportSection Section(string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(TrustPrivacy.Module, dataSet, [.. records]);

    private static Dictionary<string, object?> Record(params (string Key, object? Value)[] fields) =>
        fields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
}
