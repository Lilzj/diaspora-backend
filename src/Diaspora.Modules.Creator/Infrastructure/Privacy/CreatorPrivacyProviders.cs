using Diaspora.Modules.Creator.Application.Services;
using Diaspora.Modules.Creator.Domain.Academy;
using Diaspora.Modules.Creator.Domain.Activity;
using Diaspora.Modules.Creator.Domain.Challenges;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Creator.Domain.Milestones;
using Diaspora.Modules.Creator.Domain.Policies;
using Diaspora.Modules.Creator.Domain.Recommendations;
using Diaspora.Modules.Creator.Domain.Referrals;
using Diaspora.Modules.Creator.Domain.Rewards;
using Diaspora.Modules.Creator.Domain.Verification;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Creator.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class CreatorPrivacy
{
    public const string Module = CreatorModuleMetadata.Name;

    public const string ProfileDataSet = "creator profile";
    public const string EarningsDataSet = "creator earnings";
    public const string FundedGrantsDataSet = "grants you were paid";
    public const string GrantApplicationsDataSet = "grant applications";
    public const string VerificationDataSet = "creator verification";
    public const string ActivityDataSet = "creator activity";
    public const string MilestonesDataSet = "milestones";
    public const string ChallengesDataSet = "challenges you joined";
    public const string LearningDataSet = "course progress";
    public const string CertificatesDataSet = "course certificates";
    public const string ReferralCodeDataSet = "invitation code";
    public const string ReferralsDataSet = "invitations you made";
    public const string SignupBonusDataSet = "sign-up bonus";
    public const string RedemptionsDataSet = "rewards you redeemed";
    public const string DismissalsDataSet = "suggestions you dismissed";
    public const string InvitationDataSet = "your name on the invitation you joined with";
    public const string StaffDecisionsDataSet = "decisions you made on other creators' applications";

    // In the export only.
    public const string GrantsExportDataSet = "grants";
    public const string SharedDeviceWithheldDataSet = "checks for accounts sharing a device";
    public const string ReviewersWithheldDataSet = "who reviewed your applications";

    public const string StaffDecisionsReason =
        "Decisions made as staff belong to the record of what they are about, and stay with it.";

    public const string SharedDeviceWithheldReason =
        "Automated checks for abuse and fraud are signals for the safety team, not something you contributed.";

    public const string ReviewersWithheldReason =
        "Which member of staff decided on an application is not shared.";
}

/// <summary>
/// Erases what a member did in the creator programme (22 Dec 2026, PR 5a).
/// <para>
/// <b>Money is kept, and nothing else.</b> Their earnings, and a grant that was paid, are financial records: they stay
/// whole for as long as the law asks, under an identifier that no longer names anybody. An application nothing was
/// paid for is withdrawn, one already approved included, and deleted.
/// </para>
/// <para>
/// <b>The profile is emptied rather than deleted</b> (<see cref="CreatorProfile.Forget"/>), because those records
/// point at it. It holds no name, handle, picture, word, country, tag, flag or count, and nobody but its owner could
/// open it.
/// </para>
/// <para>
/// <b>Everything they earned in points and progress goes</b>: activity, milestones, challenges, courses and
/// certificates, their invitation code and the invitations made with it, the sign-up bonus, what they redeemed, their
/// verification. The balance itself is Financial's.
/// </para>
/// <para>
/// <b>Somebody else invited them, and keeps the invitation</b>: what became of it and what it paid. It no longer says
/// who was invited.
/// </para>
/// <para>
/// <b>An application's attachments go with it</b> (23 Dec 2026), by the application that holds them and never by the
/// text it carries. One that was paid stays whole, its attachments included.
/// </para>
/// </summary>
public sealed class CreatorDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly GrantFileClaimer _files;
    private readonly IErasureRetention _retention;
    private readonly IAuditStampScrubber _stamps;
    private readonly IClock _clock;

    public CreatorDataErasureProvider(
        DiasporaDbContext dbContext,
        GrantFileClaimer files,
        IErasureRetention retention,
        IAuditStampScrubber stamps,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _files = files;
        _retention = retention;
        _stamps = stamps;
        _clock = clock;
    }

    public string Module => CreatorPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(userId, tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(userId, tracking: true, cancellationToken);

        // Before it goes: what a withdrawal announces is read from the application as it stands.
        await WithdrawAsync(plan, cancellationToken);
        await RemoveAsync(plan, cancellationToken);

        // Whether or not an invitation was found: a run that stopped in between has already cut the link that
        // finds it.
        await _stamps.ScrubAsync<CreatorReferral>(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>The first phase: every application nothing was paid for is taken back, so that the programme knows.</summary>
    private Task WithdrawAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                foreach (var application in plan.Unfunded.Where(
                             application => application.CanWithdraw || application.State == GrantApplicationState.Approved))
                {
                    application.WithdrawUnfunded(now);
                }

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// The second phase: the stored attachments first, then what goes for good, and what says who they were from what
    /// stays.
    /// </summary>
    private Task RemoveAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var application in plan.Unfunded)
                {
                    await _files.EraseAsync(application.Id.Value, cancellationToken);
                }

                var now = _clock.UtcNow;

                _dbContext.Set<GrantApplication>().RemoveRange(plan.Unfunded);
                _dbContext.Set<CreatorVerificationApplication>().RemoveRange(plan.Verifications);
                _dbContext.Set<CreatorActivityEntry>().RemoveRange(plan.Activity);
                _dbContext.Set<CreatorMilestoneProgress>().RemoveRange(plan.Milestones);
                _dbContext.Set<CreatorChallengeEnrollment>().RemoveRange(plan.Challenges);
                _dbContext.Set<CreatorLearningProgress>().RemoveRange(plan.Learning);
                _dbContext.Set<CreatorCertificate>().RemoveRange(plan.Certificates);
                _dbContext.Set<CreatorReferral>().RemoveRange(plan.Referrals);
                _dbContext.Set<CreatorReferralCode>().RemoveRange(plan.Codes);
                _dbContext.Set<SignupBonus>().RemoveRange(plan.Bonuses);
                _dbContext.Set<CreatorRewardRedemption>().RemoveRange(plan.Redemptions);
                _dbContext.Set<CreatorRecommendationDismissal>().RemoveRange(plan.Dismissals);

                plan.Invitations.ForEach(referral => referral.ForgetInvitee(MemberProfile.ErasedDisplayName, now));
                plan.Profiles.ForEach(profile => profile.Forget(MemberProfile.ErasedDisplayName, now));
            },
            cancellationToken);

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(Guid member, bool tracking, CancellationToken cancellationToken)
    {
        var applications = await Read<GrantApplication>(tracking)
            .AsSplitQuery()
            .Where(application => application.ApplicantUserId == member)
            .ToListAsync(cancellationToken);

        return new Plan
        {
            Profiles = (await Read<CreatorProfile>(tracking)
                    .Where(profile => profile.UserId == member)
                    .ToListAsync(cancellationToken))
                .Where(profile => profile.HoldsDetails(MemberProfile.ErasedDisplayName))
                .ToList(),
            Unfunded = applications.Where(application => !application.IsFunded).ToList(),
            FundedGrants = applications.Count(application => application.IsFunded),
            Earnings = await Read<CreatorEarning>(tracking: false)
                .CountAsync(earning => earning.UserId == member, cancellationToken),
            Verifications = await Read<CreatorVerificationApplication>(tracking)
                .AsSplitQuery()
                .Where(application => application.UserId == member)
                .ToListAsync(cancellationToken),
            Activity = await Read<CreatorActivityEntry>(tracking)
                .Where(entry => entry.UserId == member)
                .ToListAsync(cancellationToken),
            Milestones = await Read<CreatorMilestoneProgress>(tracking)
                .Where(progress => progress.UserId == member)
                .ToListAsync(cancellationToken),
            Challenges = await Read<CreatorChallengeEnrollment>(tracking)
                .Where(enrolment => enrolment.UserId == member)
                .ToListAsync(cancellationToken),
            Learning = await Read<CreatorLearningProgress>(tracking)
                .AsSplitQuery()
                .Where(progress => progress.UserId == member)
                .ToListAsync(cancellationToken),
            Certificates = await Read<CreatorCertificate>(tracking)
                .Where(certificate => certificate.UserId == member)
                .ToListAsync(cancellationToken),
            Codes = await Read<CreatorReferralCode>(tracking)
                .Where(code => code.UserId == member)
                .ToListAsync(cancellationToken),
            Referrals = await Read<CreatorReferral>(tracking)
                .Where(referral => referral.ReferrerUserId == member)
                .ToListAsync(cancellationToken),
            Invitations = await Read<CreatorReferral>(tracking)
                .Where(referral => referral.InviteeUserId == member && referral.ReferrerUserId != member)
                .ToListAsync(cancellationToken),
            Bonuses = await Read<SignupBonus>(tracking)
                .Where(bonus => bonus.UserId == member)
                .ToListAsync(cancellationToken),
            Redemptions = await Read<CreatorRewardRedemption>(tracking)
                .Where(redemption => redemption.UserId == member)
                .ToListAsync(cancellationToken),
            Dismissals = await Read<CreatorRecommendationDismissal>(tracking)
                .Where(dismissal => dismissal.UserId == member)
                .ToListAsync(cancellationToken),
            StaffDecisions =
                await Read<GrantApplication>(tracking: false)
                    .Where(application => application.ApplicantUserId != member)
                    .SelectMany(application => application.Decisions)
                    .CountAsync(decision => decision.ActorUserId == member, cancellationToken)
                + await Read<CreatorVerificationApplication>(tracking: false)
                    .Where(application => application.UserId != member)
                    .SelectMany(application => application.Decisions)
                    .CountAsync(decision => decision.ActorUserId == member, cancellationToken)
        };
    }

    /// <summary>Every row of one kind. Nothing in this module is soft-deletable, and the day something is, it counts.</summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Anonymized(CreatorPrivacy.ProfileDataSet, plan.Profiles.Count),
        KeptUntil.FinancialPeriodEnds(
            _retention, CreatorPrivacy.Module, CreatorPrivacy.EarningsDataSet, plan.Earnings),
        KeptUntil.FinancialPeriodEnds(
            _retention, CreatorPrivacy.Module, CreatorPrivacy.FundedGrantsDataSet, plan.FundedGrants),
        Deleted(CreatorPrivacy.GrantApplicationsDataSet, plan.Unfunded.Count),
        Deleted(CreatorPrivacy.VerificationDataSet, plan.Verifications.Count),
        Deleted(CreatorPrivacy.ActivityDataSet, plan.Activity.Count),
        Deleted(CreatorPrivacy.MilestonesDataSet, plan.Milestones.Count),
        Deleted(CreatorPrivacy.ChallengesDataSet, plan.Challenges.Count),
        Deleted(CreatorPrivacy.LearningDataSet, plan.Learning.Count),
        Deleted(CreatorPrivacy.CertificatesDataSet, plan.Certificates.Count),
        Deleted(CreatorPrivacy.ReferralCodeDataSet, plan.Codes.Count),
        Deleted(CreatorPrivacy.ReferralsDataSet, plan.Referrals.Count),
        Deleted(CreatorPrivacy.SignupBonusDataSet, plan.Bonuses.Count),
        Deleted(CreatorPrivacy.RedemptionsDataSet, plan.Redemptions.Count),
        Deleted(CreatorPrivacy.DismissalsDataSet, plan.Dismissals.Count),
        Anonymized(CreatorPrivacy.InvitationDataSet, plan.Invitations.Count),
        Retained(CreatorPrivacy.StaffDecisionsDataSet, plan.StaffDecisions, CreatorPrivacy.StaffDecisionsReason),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(CreatorPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(CreatorPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(CreatorPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(CreatorPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        /// <summary>Their record, while it still says anything.</summary>
        public required List<CreatorProfile> Profiles { get; init; }

        public required int Earnings { get; init; }

        /// <summary>Applications no money has moved for, whatever was decided about them.</summary>
        public required List<GrantApplication> Unfunded { get; init; }

        public required int FundedGrants { get; init; }

        public required List<CreatorVerificationApplication> Verifications { get; init; }

        public required List<CreatorActivityEntry> Activity { get; init; }

        public required List<CreatorMilestoneProgress> Milestones { get; init; }

        public required List<CreatorChallengeEnrollment> Challenges { get; init; }

        public required List<CreatorLearningProgress> Learning { get; init; }

        public required List<CreatorCertificate> Certificates { get; init; }

        public required List<CreatorReferralCode> Codes { get; init; }

        /// <summary>The invitations they made.</summary>
        public required List<CreatorReferral> Referrals { get; init; }

        /// <summary>The one they joined with, which is whoever invited them's.</summary>
        public required List<CreatorReferral> Invitations { get; init; }

        public required List<SignupBonus> Bonuses { get; init; }

        public required List<CreatorRewardRedemption> Redemptions { get; init; }

        public required List<CreatorRecommendationDismissal> Dismissals { get; init; }

        public required int StaffDecisions { get; init; }
    }
}

/// <summary>
/// Gives a member back what they did in the creator programme and what it earned them (22 Dec 2026, PR 5a).
/// <para>
/// An invitation is given without the name of whoever took it up, and a decision without that of whoever made it.
/// Whether their account was flagged for sharing a device is named as withheld, as every sign the safety team works
/// from is.
/// </para>
/// </summary>
public sealed class CreatorDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public CreatorDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => CreatorPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var profiles = await Rows<CreatorProfile>()
            .Where(profile => profile.UserId == userId)
            .ToListAsync(cancellationToken);
        var earnings = await Rows<CreatorEarning>()
            .Where(earning => earning.UserId == userId)
            .OrderBy(earning => earning.OccurredAt)
            .ToListAsync(cancellationToken);
        var applications = await Rows<GrantApplication>()
            .AsSplitQuery()
            .Where(application => application.ApplicantUserId == userId)
            .OrderBy(application => application.CreatedAt)
            .ToListAsync(cancellationToken);
        var verifications = await Rows<CreatorVerificationApplication>()
            .AsSplitQuery()
            .Where(application => application.UserId == userId)
            .OrderBy(application => application.StartedAt)
            .ToListAsync(cancellationToken);
        var activity = await Rows<CreatorActivityEntry>()
            .Where(entry => entry.UserId == userId)
            .OrderBy(entry => entry.OccurredAt)
            .ToListAsync(cancellationToken);
        var milestones = await Rows<CreatorMilestoneProgress>()
            .Where(progress => progress.UserId == userId)
            .OrderBy(progress => progress.CreatedAt)
            .ToListAsync(cancellationToken);
        var challenges = await Rows<CreatorChallengeEnrollment>()
            .Where(enrolment => enrolment.UserId == userId)
            .OrderBy(enrolment => enrolment.JoinedAt)
            .ToListAsync(cancellationToken);
        var learning = await Rows<CreatorLearningProgress>()
            .AsSplitQuery()
            .Where(progress => progress.UserId == userId)
            .OrderBy(progress => progress.CreatedAt)
            .ToListAsync(cancellationToken);
        var certificates = await Rows<CreatorCertificate>()
            .Where(certificate => certificate.UserId == userId)
            .OrderBy(certificate => certificate.IssuedAt)
            .ToListAsync(cancellationToken);
        var codes = await Rows<CreatorReferralCode>()
            .Where(code => code.UserId == userId)
            .ToListAsync(cancellationToken);
        var referrals = await Rows<CreatorReferral>()
            .Where(referral => referral.ReferrerUserId == userId)
            .OrderBy(referral => referral.InvitedAt)
            .ToListAsync(cancellationToken);
        var invitations = await Rows<CreatorReferral>()
            .Where(referral => referral.InviteeUserId == userId)
            .OrderBy(referral => referral.InvitedAt)
            .ToListAsync(cancellationToken);
        var bonuses = await Rows<SignupBonus>()
            .Where(bonus => bonus.UserId == userId)
            .ToListAsync(cancellationToken);
        var redemptions = await Rows<CreatorRewardRedemption>()
            .Where(redemption => redemption.UserId == userId)
            .OrderBy(redemption => redemption.CreatedAt)
            .ToListAsync(cancellationToken);
        var dismissals = await Rows<CreatorRecommendationDismissal>()
            .Where(dismissal => dismissal.UserId == userId)
            .OrderBy(dismissal => dismissal.DismissedAt)
            .ToListAsync(cancellationToken);

        var grantIds = applications.Select(application => application.GrantId).Distinct().ToList();
        var grants = await Rows<CommunityGrant>()
            .Where(grant => grantIds.Contains(grant.Id))
            .Select(grant => new { grant.Id, grant.Title })
            .ToDictionaryAsync(row => row.Id, row => row.Title, cancellationToken);

        var challengeIds = challenges.Select(enrolment => enrolment.ChallengeId).Distinct().ToList();
        var joined = await Rows<CreatorChallenge>()
            .Where(challenge => challengeIds.Contains(challenge.Id))
            .Select(challenge => new { challenge.Id, challenge.Title })
            .ToDictionaryAsync(row => row.Id, row => row.Title, cancellationToken);

        return
        [
            Section(CreatorPrivacy.ProfileDataSet, profiles.Select(Profile)),
            Section(CreatorPrivacy.EarningsDataSet, earnings.Select(Earning)),
            Section(
                CreatorPrivacy.GrantsExportDataSet,
                applications.Select(application => Grant(application, grants.GetValueOrDefault(application.GrantId)))),
            Section(CreatorPrivacy.VerificationDataSet, verifications.Select(Verification)),
            Section(
                CreatorPrivacy.ActivityDataSet,
                activity.Select(entry => Record(
                    ("action", entry.ActionType),
                    ("weight", entry.Weight),
                    ("subject", entry.SubjectType),
                    ("subjectId", entry.SubjectId),
                    ("country", entry.CountryCode),
                    ("at", entry.OccurredAt)))),
            Section(
                CreatorPrivacy.MilestonesDataSet,
                milestones.Select(progress => Record(
                    ("milestone", progress.MilestoneKey),
                    ("state", progress.State.ToString()),
                    ("reached", progress.Current),
                    ("target", progress.Target),
                    ("pointsGranted", progress.RewardPointsGranted),
                    ("completedAt", progress.CompletedAt),
                    ("claimedAt", progress.ClaimedAt)))),
            Section(
                CreatorPrivacy.ChallengesDataSet,
                challenges.Select(enrolment => Record(
                    ("challenge", joined.GetValueOrDefault(enrolment.ChallengeId)),
                    ("state", enrolment.State.ToString()),
                    ("score", enrolment.Score),
                    ("pointsGranted", enrolment.RewardPointsGranted),
                    ("joinedAt", enrolment.JoinedAt),
                    ("completedAt", enrolment.CompletedAt)))),
            Section(
                CreatorPrivacy.LearningDataSet,
                learning.Select(progress => Record(
                    ("course", progress.CourseSlug),
                    ("state", progress.State.ToString()),
                    ("isSaved", progress.IsSaved),
                    ("lessonsCompleted", progress.CompletedLessons.Count),
                    ("quizzes", progress.Attempts
                        .Select(attempt => Record(
                            ("attempts", attempt.AttemptCount),
                            ("passed", attempt.Passed),
                            ("lastScore", attempt.LastScore),
                            ("lastAttemptAt", attempt.LastAttemptAt)))
                        .ToList()),
                    ("startedAt", progress.StartedAt),
                    ("completedAt", progress.CompletedAt)))),
            Section(
                CreatorPrivacy.CertificatesDataSet,
                certificates.Select(certificate => Record(
                    ("course", certificate.CourseTitle),
                    ("name", certificate.RecipientName),
                    ("reference", certificate.VerificationReference),
                    ("issuedAt", certificate.IssuedAt)))),
            Section(
                CreatorPrivacy.ReferralCodeDataSet,
                codes.Select(code => Record(
                    ("code", code.Code), ("isActive", code.IsActive), ("issuedAt", code.IssuedAt)))),
            Section(
                CreatorPrivacy.ReferralsDataSet,
                referrals.Select(referral => Record(
                    ("state", referral.State.ToString()),
                    ("reason", referral.StateReason),
                    ("points", referral.RewardPoints),
                    ("invitedAt", referral.InvitedAt),
                    ("joinedAt", referral.SignedUpAt),
                    ("qualifiedAt", referral.QualifiedAt)))),

            // What whoever invited them is shown. Not who that is.
            Section(
                CreatorPrivacy.InvitationDataSet,
                invitations.Select(referral => Record(
                    ("shownAs", referral.InviteeLabel), ("joinedAt", referral.SignedUpAt)))),
            Section(
                CreatorPrivacy.SignupBonusDataSet,
                bonuses.Select(bonus => Record(
                    ("points", bonus.Points),
                    ("state", bonus.State.ToString()),
                    ("reason", bonus.MemberSafeReason),
                    ("offeredAt", bonus.CreatedAt),
                    ("awardedAt", bonus.AwardedAt),
                    ("expiresAt", bonus.ExpiresAt)))),
            Section(
                CreatorPrivacy.RedemptionsDataSet,
                redemptions.Select(redemption => Record(
                    ("reward", redemption.RewardTitle),
                    ("points", redemption.PointsSpent),
                    ("state", redemption.State.ToString()),
                    ("reason", redemption.RejectionReason),
                    ("redeemedAt", redemption.CreatedAt),
                    ("completedAt", redemption.CompletedAt)))),
            Section(
                CreatorPrivacy.DismissalsDataSet,
                dismissals.Select(dismissal => Record(
                    ("suggestion", dismissal.RecommendationId), ("dismissedAt", dismissal.DismissedAt)))),
            ExportSection.Withheld(
                CreatorPrivacy.Module,
                CreatorPrivacy.SharedDeviceWithheldDataSet,
                CreatorPrivacy.SharedDeviceWithheldReason),
            ExportSection.Withheld(
                CreatorPrivacy.Module, CreatorPrivacy.ReviewersWithheldDataSet, CreatorPrivacy.ReviewersWithheldReason),
        ];
    }

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    private static Dictionary<string, object?> Profile(CreatorProfile profile) =>
        Record(
            ("creatorId", profile.Id.Value),
            ("displayName", profile.DisplayName),
            ("handle", profile.Handle),
            ("bio", profile.Bio),
            ("country", profile.CountryCode),
            ("avatarUrl", profile.AvatarUrl),
            ("coverImageUrl", profile.CoverImageUrl),
            ("status", profile.Status.ToString()),
            ("earnedStatus", profile.EarnedStatus.ToString()),
            ("isVerified", profile.IsVerifiedCreator),
            ("isRestricted", profile.IsRestricted),
            ("isSuspended", profile.IsSuspended),
            ("standingReason", profile.StandingReason),
            ("isDiscoverable", profile.IsDiscoverable),
            ("categories", profile.TagValues(CreatorTagKind.Category)),
            ("expertise", profile.TagValues(CreatorTagKind.Expertise)),
            ("languages", profile.TagValues(CreatorTagKind.Language)),
            ("followers", profile.Followers),
            ("following", profile.Following),
            ("published", profile.TotalContentPublished),
            ("helpfulVotes", profile.TotalHelpfulVotes),
            ("recognisedActions", profile.RecognisedActions),
            ("contributionScore", profile.WeightedContributionScore),
            ("joinedAt", profile.JoinedAt));

    private static Dictionary<string, object?> Earning(CreatorEarning earning) =>
        Record(
            ("source", earning.Source.ToString()),
            ("state", earning.State.ToString()),
            ("amountMinorUnits", earning.AmountMinorUnits),
            ("grossMinorUnits", earning.GrossMinorUnits),
            ("currency", earning.Currency),
            ("subject", earning.SubjectType),
            ("subjectId", earning.SubjectId),
            ("reason", earning.StateReason),
            ("earnedAt", earning.OccurredAt),
            ("settledAt", earning.SettledAt));

    private static Dictionary<string, object?> Grant(GrantApplication application, string? grant) =>
        Record(
            ("applicationId", application.Id.Value),
            ("grant", grant),
            ("state", application.State.ToString()),
            ("requestedMinorUnits", application.RequestedMinorUnits),
            ("awardedMinorUnits", application.AwardedMinorUnits),
            ("currency", application.Currency),
            ("answers", application.Answers
                .Select(answer => Record(("question", answer.FieldKey), ("answer", answer.Value)))
                .ToList()),
            ("attachments", application.Attachments
                .Select(attachment => Record(("reference", attachment.Reference), ("attachedAt", attachment.AttachedAt)))
                .ToList()),
            ("declarations", application.AcceptedDeclarations.Select(declaration => declaration.Key).ToList()),
            ("requests", application.InformationRequests
                .Select(request => Record(("request", request.Text), ("requestedAt", request.RequestedAt)))
                .ToList()),
            ("reports", application.Reports
                .Select(report => Record(
                    ("title", report.Title),
                    ("state", report.State.ToString()),
                    ("summary", report.Summary),
                    ("dueAt", report.DueAt),
                    ("submittedAt", report.SubmittedAt)))
                .ToList()),
            ("history", application.Decisions
                .Select(decision => Record(
                    ("from", decision.PreviousState.ToString()),
                    ("to", decision.CurrentState.ToString()),
                    ("at", decision.OccurredAt)))
                .ToList()),
            ("decisionReason", application.DecisionReason),
            ("startedAt", application.CreatedAt),
            ("submittedAt", application.SubmittedAt),
            ("decidedAt", application.DecidedAt));

    private static Dictionary<string, object?> Verification(CreatorVerificationApplication application) =>
        Record(
            ("state", application.State.ToString()),
            ("note", application.Note),
            ("evidence", application.Evidence
                .Select(evidence => Record(
                    ("kind", evidence.Kind),
                    ("label", evidence.Label),
                    ("status", evidence.Status.ToString()),
                    ("reason", evidence.RejectionReason),
                    ("uploadedAt", evidence.UploadedAt)))
                .ToList()),
            ("decisionReason", application.DecisionReason),
            ("hasAppealed", application.HasAppealed),
            ("appealReason", application.AppealReason),
            ("startedAt", application.StartedAt),
            ("submittedAt", application.SubmittedAt),
            ("decidedAt", application.DecidedAt),
            ("expiresAt", application.ExpiresAt));

    private static Dictionary<string, object?> Record(params (string Key, object? Value)[] fields) =>
        fields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(CreatorPrivacy.Module, dataSet, [.. records]);
}
