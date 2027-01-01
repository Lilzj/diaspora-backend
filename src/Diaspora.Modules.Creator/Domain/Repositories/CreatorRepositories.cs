using Diaspora.Modules.Creator.Domain.Academy;
using Diaspora.Modules.Creator.Domain.Activity;
using Diaspora.Modules.Creator.Domain.Challenges;
using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Milestones;
using Diaspora.Modules.Creator.Domain.Recommendations;
using Diaspora.Modules.Creator.Domain.Referrals;
using Diaspora.Modules.Creator.Domain.Rewards;
using Diaspora.Modules.Creator.Domain.Verification;

namespace Diaspora.Modules.Creator.Domain.Repositories;

// ════════════════════════════════════════════════════════════════════════════════════════════════
// Retrieval and staging, one interface per aggregate.
//
// Every method that returns a collection is either bounded by a page or bounded by an aggregate it
// belongs to. IReadRepository's own documentation states the rule the platform enforces: "no filter
// and no paging is an unbounded table scan as a public API."
//
// A lookup by idempotency key appears on every aggregate a keyed write creates, because that is
// B15's primitive and this module copies it rather than inventing a key store.
// ════════════════════════════════════════════════════════════════════════════════════════════════

public interface ICreatorProfileRepository
{
    void Add(CreatorProfile creator);

    void Update(CreatorProfile creator);

    Task<CreatorProfile?> GetAsync(CreatorId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// A member's creator record, staged or saved.
    /// <para>
    /// Consults the change tracker first, for the reason B15's reward repository does: a consumer
    /// that opens a record and immediately writes against it does both in one unit of work, and a
    /// lookup that only asked the database would open a second one for the unique index to refuse.
    /// </para>
    /// </summary>
    Task<CreatorProfile?> FindByUserAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Several creators by identifier, for a leaderboard's or a directory's hydration.</summary>
    Task<IReadOnlyList<CreatorProfile>> GetManyAsync(
        IReadOnlyCollection<CreatorId> ids, CancellationToken cancellationToken = default);

    /// <summary>
    /// The public directory. Every visibility rule is applied inside this query — see
    /// <c>CreatorDirectoryQuery</c> and the register's warning about client-side privacy filters.
    /// </summary>
    Task<CreatorDirectoryPage> SearchAsync(
        CreatorDirectoryFilter filter, CancellationToken cancellationToken = default);

    /// <summary>Facet counts over the same predicate the search applies. Never a wider one.</summary>
    Task<CreatorDirectoryFacets> FacetsAsync(
        CreatorDirectoryFilter filter, CancellationToken cancellationToken = default);
}

public interface ICreatorVerificationRepository
{
    void Add(CreatorVerificationApplication application);

    void Update(CreatorVerificationApplication application);

    Task<CreatorVerificationApplication?> GetAsync(
        CreatorVerificationApplicationId id, CancellationToken cancellationToken = default);

    Task<CreatorVerificationApplication?> FindForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<CreatorVerificationApplication?> FindByIdempotencyKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// The applications a reviewer has to decide, the longest waiting first. All of them, or the ones
    /// in one of the three states that are a reviewer's to act on. Not tracked.
    /// </summary>
    Task<IReadOnlyList<CreatorVerificationApplication>> ListForReviewAsync(
        CreatorVerificationState? state, int take, CancellationToken cancellationToken = default);

    /// <summary>Approvals that have run out. The expiry sweep's page.</summary>
    Task<IReadOnlyList<CreatorVerificationApplication>> ListLapsedAsync(
        DateTimeOffset asOf, int take, CancellationToken cancellationToken = default);
}

public interface ICreatorMilestoneRepository
{
    void Add(CreatorMilestoneDefinition definition);

    Task<IReadOnlyList<CreatorMilestoneDefinition>> ListActiveAsync(
        CancellationToken cancellationToken = default);

    Task<CreatorMilestoneDefinition?> GetAsync(
        CreatorMilestoneId id, CancellationToken cancellationToken = default);

    Task<CreatorMilestoneDefinition?> FindByKeyAsync(
        string key, CancellationToken cancellationToken = default);

    /// <summary>Definitions naming an action type, for the consumer that records activity.</summary>
    Task<IReadOnlyList<CreatorMilestoneDefinition>> ListForActionAsync(
        string actionType, CancellationToken cancellationToken = default);
}

public interface ICreatorMilestoneProgressRepository
{
    void Add(CreatorMilestoneProgress progress);

    void Update(CreatorMilestoneProgress progress);

    Task<CreatorMilestoneProgress?> GetAsync(
        CreatorMilestoneProgressId id, CancellationToken cancellationToken = default);

    Task<CreatorMilestoneProgress?> FindAsync(
        CreatorId creatorId, CreatorMilestoneId milestoneId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorMilestoneProgress>> ListForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<CreatorMilestoneProgress?> FindByClaimKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);
}

public interface ICreatorChallengeRepository
{
    void Add(CreatorChallenge challenge);

    Task<CreatorChallenge?> GetAsync(
        CreatorChallengeId id, CancellationToken cancellationToken = default);

    Task<CreatorChallenge?> FindByKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorChallenge>> ListPublishedAsync(
        int take, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorChallenge>> ListForActionAsync(
        string actionType, DateTimeOffset asOf, CancellationToken cancellationToken = default);
}

public interface ICreatorChallengeEnrollmentRepository
{
    void Add(CreatorChallengeEnrollment enrollment);

    void Update(CreatorChallengeEnrollment enrollment);

    Task<CreatorChallengeEnrollment?> GetAsync(
        CreatorChallengeEnrollmentId id, CancellationToken cancellationToken = default);

    Task<CreatorChallengeEnrollment?> FindAsync(
        CreatorChallengeId challengeId, CreatorId creatorId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorChallengeEnrollment>> ListForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorChallengeEnrollment>> ListForChallengeAsync(
        CreatorChallengeId challengeId, CancellationToken cancellationToken = default);

    /// <summary>The challenge's ranking, ordered and paged inside the query.</summary>
    Task<IReadOnlyList<CreatorChallengeEnrollment>> ListLeaderboardAsync(
        CreatorChallengeId challengeId, int take, CancellationToken cancellationToken = default);

    /// <summary>Where one enrolment sits in that ranking, without paging to find it.</summary>
    Task<int> RankOfAsync(
        CreatorChallengeId challengeId, long score, CancellationToken cancellationToken = default);

    Task<CreatorChallengeEnrollment?> FindByJoinKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);

    Task<CreatorChallengeEnrollment?> FindByClaimKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);
}

public interface ICommunityGrantRepository
{
    void Add(CommunityGrant grant);

    Task<CommunityGrant?> GetAsync(CommunityGrantId id, CancellationToken cancellationToken = default);

    Task<CommunityGrant?> FindByKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CommunityGrant>> ListAsync(
        string? category,
        string? countryCode,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>Every grant, published or not, newest first. For the administrators' list.</summary>
    Task<IReadOnlyList<CommunityGrant>> ListAllAsync(int take, CancellationToken cancellationToken = default);
}

public interface IGrantApplicationRepository
{
    void Add(GrantApplication application);

    void Update(GrantApplication application);

    Task<GrantApplication?> GetAsync(
        GrantApplicationId id, CancellationToken cancellationToken = default);

    Task<GrantApplication?> FindForCreatorAsync(
        CommunityGrantId grantId, CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GrantApplication>> ListForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<GrantApplication>> ListForReviewAsync(
        CommunityGrantId? grantId,
        GrantApplicationState? state,
        int take,
        CancellationToken cancellationToken = default);

    Task<GrantApplication?> FindBySubmitKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Authoring the academy: adding a section, a course, a lesson or a quiz, and the key lookups a
/// seeder uses to stay idempotent.
/// <para>
/// Changes when the content format changes. <see cref="ListSectionsAsync"/> is declared here as
/// well as on the catalogue, because the seeder lists the sections it is about to attach courses
/// to.
/// </para>
/// </summary>
public interface IAcademyRepository
{
    void AddSection(AcademySection section);

    void AddCourse(AcademyCourse course);

    void AddLesson(AcademyLesson lesson);

    void AddQuiz(AcademyQuiz quiz);

    void UpdateCourse(AcademyCourse course);

    Task<AcademyCourse?> FindCourseBySlugAsync(
        string slug, CancellationToken cancellationToken = default);

    Task<AcademyLesson?> FindLessonByKeyAsync(
        AcademyCourseId courseId, string key, CancellationToken cancellationToken = default);

    Task<AcademyQuiz?> FindQuizByKeyAsync(string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AcademySection>> ListSectionsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Browsing the academy: the sections, the courses in one, the lessons in a course, and a quiz.
/// <para>
/// What a learner's screens ask. Six of the module's eleven academy consumers need nothing else,
/// and none of them can write.
/// </para>
/// </summary>
public interface IAcademyCatalogue
{
    Task<IReadOnlyList<AcademySection>> ListSectionsAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AcademyCourse>> ListCoursesAsync(
        string? sectionKey, CourseLevel? level, CancellationToken cancellationToken = default);

    Task<AcademyCourse?> GetCourseAsync(
        AcademyCourseId id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AcademyLesson>> ListLessonsAsync(
        AcademyCourseId courseId, CancellationToken cancellationToken = default);

    Task<AcademyLesson?> GetLessonAsync(
        AcademyLessonId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The quiz, with its answer key. The only repository method that loads it, and its callers are
    /// the grader and the seeder.
    /// </summary>
    Task<AcademyQuiz?> GetQuizAsync(AcademyQuizId id, CancellationToken cancellationToken = default);
}

public interface ICreatorLearningProgressRepository
{
    void Add(CreatorLearningProgress progress);

    void Update(CreatorLearningProgress progress);

    Task<CreatorLearningProgress?> FindAsync(
        CreatorId creatorId, AcademyCourseId courseId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorLearningProgress>> ListForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);
}

public interface ICreatorCertificateRepository
{
    void Add(CreatorCertificate certificate);

    Task<IReadOnlyList<CreatorCertificate>> ListForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<CreatorCertificate?> FindForCourseAsync(
        CreatorId creatorId, AcademyCourseId courseId, CancellationToken cancellationToken = default);
}

public interface ICreatorReferralRepository
{
    void AddCode(CreatorReferralCode code);

    void AddReferral(CreatorReferral referral);

    void UpdateReferral(CreatorReferral referral);

    Task<CreatorReferralCode?> FindCodeForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<CreatorReferralCode?> FindCodeAsync(
        string code, CancellationToken cancellationToken = default);

    Task<CreatorReferral?> GetAsync(CreatorReferralId id, CancellationToken cancellationToken = default);

    Task<CreatorReferral?> FindByInviteeAsync(
        Guid inviteeUserId, CancellationToken cancellationToken = default);

    Task<ReferralCounts> CountsForCreatorAsync(
        CreatorId creatorId, CancellationToken cancellationToken = default);

    Task<ReferralPage> ListForCreatorAsync(
        CreatorId creatorId,
        string? cursor,
        int take,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CreatorReferral>> ListLapsedAsync(
        DateTimeOffset asOf, int take, CancellationToken cancellationToken = default);
}

public interface ISignupBonusRepository
{
    void Add(SignupBonus bonus);

    void Update(SignupBonus bonus);

    Task<SignupBonus?> FindForUserAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<SignupBonus?> FindByAcknowledgeKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// The reward catalogue: what a creator can redeem points for.
/// <para>
/// One of three repositories that used to be one. The reward definitions, the point rules and the
/// redemptions are three aggregates with three lifecycles, and the single interface meant the
/// points engine — which only ever resolves a rule for an action — depended on all sixteen
/// members of all three.
/// </para>
/// </summary>
public interface ICreatorRewardRepository
{
    void AddReward(CreatorRewardDefinition reward);

    Task<IReadOnlyList<CreatorRewardDefinition>> ListRewardsAsync(
        CancellationToken cancellationToken = default);

    Task<CreatorRewardDefinition?> GetRewardAsync(
        CreatorRewardId id, CancellationToken cancellationToken = default);

    Task<CreatorRewardDefinition?> FindRewardByKeyAsync(
        string key, CancellationToken cancellationToken = default);
}
/// <summary>
/// The point rules: what earns a creator points, and how many.
/// <para>
/// Read by the points engine on every scoring action, which is why it is worth it not depending
/// on redemptions at all.
/// </para>
/// </summary>
public interface ICreatorPointRuleRepository
{
    void AddRule(CreatorPointRule rule);

    Task<IReadOnlyList<CreatorPointRule>> ListRulesAsync(CancellationToken cancellationToken = default);

    Task<CreatorPointRule?> FindRuleByKeyAsync(
        string key, CancellationToken cancellationToken = default);

    Task<CreatorPointRule?> FindRuleForActionAsync(
        string actionType, CancellationToken cancellationToken = default);
}
/// <summary>
/// A creator's redemptions: claiming a reward, and the review queue that settles it.
/// <para>
/// Carries the idempotency lookup and the per-reward counters a claim is checked against, because
/// those questions are about a redemption rather than about the reward it names.
/// </para>
/// </summary>
public interface ICreatorRewardRedemptionRepository
{
    void AddRedemption(CreatorRewardRedemption redemption);

    void UpdateRedemption(CreatorRewardRedemption redemption);

    Task<IReadOnlyList<CreatorRewardRedemption>> ListRedemptionsAsync(
        CreatorId creatorId, int take, CancellationToken cancellationToken = default);

    /// <summary>One redemption, tracked, for a staff decision.</summary>
    Task<CreatorRewardRedemption?> GetRedemptionAsync(
        CreatorRewardRedemptionId id, CancellationToken cancellationToken = default);

    /// <summary>The fulfilment queue across all members, oldest first so nothing waits forever.</summary>
    Task<IReadOnlyList<CreatorRewardRedemption>> ListRedemptionsForReviewAsync(
        CreatorRewardState? state, int take, CancellationToken cancellationToken = default);

    /// <summary>How many times this creator has redeemed one reward. The per-creator cap's input.</summary>
    Task<int> CountRedemptionsAsync(
        CreatorId creatorId, CreatorRewardId rewardId, CancellationToken cancellationToken = default);

    /// <summary>When this creator last redeemed one reward. The cooldown's input.</summary>
    Task<DateTimeOffset?> LastRedeemedAtAsync(
        CreatorId creatorId, CreatorRewardId rewardId, CancellationToken cancellationToken = default);

    Task<CreatorRewardRedemption?> FindByIdempotencyKeyAsync(
        CreatorId creatorId, string key, CancellationToken cancellationToken = default);
}

/// <summary>
/// One creator's recorded earnings.
/// <para>
/// Reads only, plus the idempotency check. Nothing here aggregates in memory: a revenue summary over
/// a lifetime of earnings is a database sum, and loading every row to add them up is how a dashboard
/// becomes slower every month it is used.
/// </para>
/// </summary>
public interface ICreatorEarningRepository
{
    void Add(CreatorEarning earning);

    /// <summary>Whether this producing event has already been recorded. The idempotency barrier.</summary>
    Task<bool> ExistsAsync(string sourceReference, CancellationToken cancellationToken = default);

    /// <summary>The earning that came from one of these, to change it. See <see cref="CreatorEarningReference"/>.</summary>
    Task<CreatorEarning?> FindBySourceAsync(
        IReadOnlyCollection<string> sourceReferences, CancellationToken cancellationToken = default);

    /// <summary>
    /// One creator's earnings, newest first, optionally narrowed.
    /// <para>
    /// <paramref name="cursor"/> is a position in the ledger rather than a timestamp, because two
    /// earnings can share an instant — one purchase settling against two subjects records both at
    /// the same <c>OccurredAt</c> — and a timestamp cursor would drop one of them. It is the
    /// platform's token, read back through <c>CursorBoundary</c> (ADR-017).
    /// </para>
    /// </summary>
    Task<CreatorEarningPage> ListForCreatorAsync(
        CreatorId creatorId,
        CreatorEarningState? state,
        CreatorEarningSource? source,
        string? cursor,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Totals per state, summed at the database.
    /// <para>
    /// Keyed by state and currency together: a creator paid in two currencies has two totals, and
    /// adding them would produce a number that is not money in any currency.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<(CreatorEarningState State, string Currency, long MinorUnits, int Count)>>
        SumByStateAsync(
            CreatorId creatorId, DateTimeOffset? since, CancellationToken cancellationToken = default);

    /// <summary>
    /// Totals per source, summed at the database. Same currency rule as above. What was taken back is left out, as it is
    /// from what a creator has earned in all: each source is shown as a part of that.
    /// </summary>
    Task<IReadOnlyList<(CreatorEarningSource Source, string Currency, long MinorUnits, int Count)>>
        SumBySourceAsync(
            CreatorId creatorId, DateTimeOffset? since, CancellationToken cancellationToken = default);

    /// <summary>
    /// Earnings that have cleared their waiting period and are still pending, oldest first, but for those of
    /// <paramref name="except"/>: members who have been erased, whose earnings are never paid.
    /// </summary>
    Task<IReadOnlyList<CreatorEarning>> ListClearableAsync(
        DateTimeOffset clearedBefore,
        int take,
        IReadOnlyCollection<Guid> except,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What one member has earned that has not cleared yet, read-only. By member rather than by creator, because
    /// it is asked about an account that is being deleted (22 Dec 2026).
    /// </summary>
    Task<IReadOnlyList<CreatorEarning>> ListPendingForUserAsync(
        Guid userId, CancellationToken cancellationToken = default);
}

public interface ICreatorActivityRepository
{
    void Add(CreatorActivityEntry entry);

    /// <summary>Whether this producing event has already been counted for this creator.</summary>
    Task<bool> ExistsAsync(
        CreatorId creatorId, string sourceReference, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many contributions to the community this creator has made, optionally since a moment
    /// (<see cref="Policies.CreatorActivityTypes.CommunityContributions"/>). What a referral's
    /// qualification reads.
    /// </summary>
    Task<long> CountForCreatorAsync(
        CreatorId creatorId, DateTimeOffset? since, CancellationToken cancellationToken = default);

    /// <summary>
    /// One creator's own entries, newest first.
    /// <para>
    /// <b>The read this interface was missing.</b> It could count entries, count one action, rank a
    /// leaderboard and answer whether a source event had been seen — everything except hand back
    /// the rows. So the platform recorded a creator's activity faithfully and had no way to show it
    /// to them, and the workspace carried *"Diaspora cannot show your activity history yet"* over a
    /// table that was being written to on every publish.
    /// </para>
    /// <para>
    /// Cursor-paged rather than offset-paged: an active creator's history grows while they are
    /// reading it, and an offset would show them the same entry twice. The cursor is the
    /// platform's — a <c>CreatorCursor</c> token read back through <c>CursorBoundary</c> — because
    /// entries sharing an instant are the ordinary case here and a bare timestamp loses them
    /// (ADR-017).
    /// </para>
    /// </summary>
    Task<CreatorActivityPage> ListForCreatorAsync(
        CreatorId creatorId,
        string? cursor,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>How many times one action has happened for one creator since a moment.</summary>
    Task<long> CountActionAsync(
        CreatorId creatorId,
        string actionType,
        DateTimeOffset? since,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The leaderboard, computed in the database.
    /// <para>
    /// Grouped, summed and ordered by the provider rather than in memory, because a leaderboard
    /// that materialised every entry to rank twenty creators would fall over on the first busy
    /// month.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<LeaderboardRow>> LeaderboardAsync(
        LeaderboardQuery query, CancellationToken cancellationToken = default);

    /// <summary>One creator's own row, whether or not it is on the page.</summary>
    Task<LeaderboardRow?> ViewerRowAsync(
        LeaderboardQuery query, CreatorId creatorId, CancellationToken cancellationToken = default);
}

// ── Query shapes ────────────────────────────────────────────────────────────────────────────────

/// <summary>Everything the public creator directory filters on.</summary>
public sealed record CreatorDirectoryFilter
{
    public string? Query { get; init; }

    public string? CountryCode { get; init; }

    public string? Category { get; init; }

    public string? Expertise { get; init; }

    public string? Language { get; init; }

    /// <summary>Only creators who hold the creator-programme verification.</summary>
    public bool? Verified { get; init; }

    public string? Cursor { get; init; }

    public int Take { get; init; } = 20;
}

public sealed record CreatorDirectoryPage(
    IReadOnlyList<CreatorProfile> Creators, string? NextCursor, bool HasMore);

/// <summary>
/// Facet counts over the visible set.
/// <para>
/// <b>Computed under the same visibility predicate the search applies.</b> The register: "A private
/// creator must not affect public facet counts in a way that reveals their existence."
/// </para>
/// </summary>
public sealed record CreatorDirectoryFacets(
    IReadOnlyList<FacetCount> Countries,
    IReadOnlyList<FacetCount> Categories,
    IReadOnlyList<FacetCount> Expertise,
    IReadOnlyList<FacetCount> Languages,
    int VerifiedCount,
    int TotalCount);

public sealed record FacetCount(string Value, int Count);

/// <summary>The four counters the referral dashboard shows, kept distinct.</summary>
public sealed record ReferralCounts(
    int Invited, int SignedUp, int Qualified, int Rewarded, int PendingRewards, long PointsEarned);

public sealed record ReferralPage(
    IReadOnlyList<CreatorReferral> Referrals, string? NextCursor, bool HasMore);

/// <summary>One page of a creator's recognised activity, and where to resume.</summary>
public sealed record CreatorActivityPage(
    IReadOnlyList<CreatorActivityEntry> Entries, string? NextCursor, bool HasMore);

/// <summary>One page of a creator's ledger, and where to resume.</summary>
public sealed record CreatorEarningPage(
    IReadOnlyList<CreatorEarning> Earnings, string? NextCursor, bool HasMore);

/// <summary>What a leaderboard is being asked for.</summary>
public sealed record LeaderboardQuery
{
    public required LeaderboardScope Scope { get; init; }

    public required LeaderboardPeriod Period { get; init; }

    public string? CountryCode { get; init; }

    public Guid? CommunityId { get; init; }

    public int Take { get; init; } = 20;

    /// <summary>The moment the ranking is computed for. Passed in so a test can pin it.</summary>
    public required DateTimeOffset AsOf { get; init; }
}

/// <summary>One row of a ranking, before the creator is hydrated onto it.</summary>
public sealed record LeaderboardRow(CreatorId CreatorId, long Score, int Rank);

/// <summary>The recommendations a member has dismissed. Read whole: a member dismisses a handful.</summary>
public interface ICreatorRecommendationDismissalRepository
{
    void Add(CreatorRecommendationDismissal dismissal);

    Task<bool> ExistsAsync(Guid userId, string recommendationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyCollection<string>> ListIdsForUserAsync(Guid userId, CancellationToken cancellationToken = default);
}
