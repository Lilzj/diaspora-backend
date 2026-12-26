using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.ValueObjects;

namespace Diaspora.Modules.Financial.Domain.Placements;

/// <summary>
/// A placement's own persistence: create, load, save. Three members.
/// </summary>
public interface IPlacementRepository
{
    void Add(Placement placement);

    void Update(Placement placement);

    Task<Placement?> FindAsync(PlacementId placementId, CancellationToken cancellationToken = default);
}

/// <summary>
/// The batches the placement sweeps walk: due to start, lapsed, expiring, paused by moderation,
/// and what there is over one subject.
/// <para>
/// Tracked aggregates whose callers move them through their states, so they belong beside the
/// writes rather than on a role that reports. The sweeps take this role and the repository, which
/// is the honest shape: they read a batch and they save it.
/// </para>
/// </summary>
public interface IPlacementSchedule
{
    /// <summary>
    /// Scheduled placements that are paid for and whose window has opened.
    /// <para>
    /// The payment is asked for in the query: a batch filled with those that still wait for theirs
    /// would keep everybody else's from starting.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Placement>> ListDueAsync(
        DateTimeOffset asOf, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Running placements whose window has closed and which nothing has ended yet. One that never
    /// started has used none of its days, so it does not lapse.
    /// </summary>
    Task<IReadOnlyList<Placement>> ListLapsedAsync(
        DateTimeOffset asOf, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Running placements whose window closes within a lead time and which have not been announced.
    /// <para>
    /// The filter on <c>ExpiryAnnouncedFor</c> is in the query rather than in the sweep so a
    /// deployment with a hundred thousand placements does not load the ones it has already warned
    /// about on every pass.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Placement>> ListExpiringAsync(
        DateTimeOffset asOf,
        DateTimeOffset until,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>Every placement over a subject that a moderation decision paused.</summary>
    Task<IReadOnlyList<Placement>> ListPausedForModerationAsync(
        SubjectReference subject, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every placement over a subject that is running or waiting to run: what a moderation decision
    /// that takes the subject out of view pauses.
    /// </summary>
    Task<IReadOnlyList<Placement>> ListRunningOrScheduledForSubjectAsync(
        SubjectReference subject, CancellationToken cancellationToken = default);

    /// <summary>
    /// Every placement over a subject that is running, paused or waiting to run, and those that ran
    /// out, because their buyer can still pay for more days.
    /// </summary>
    Task<IReadOnlyList<Placement>> ListRenewableForSubjectAsync(
        SubjectReference subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// What is live, for whom, and how much of it: the active placements for a subject or many, a
/// purchaser's own, the active count, and the overlap check a new placement is tested against.
/// </summary>
public interface IPlacementFacts
{
    /// <summary>
    /// Every placement currently in force over a subject.
    /// <para>
    /// The question every consuming surface actually asks, and the reason this module needs no
    /// knowledge of what a listing is: a caller passes a type and an identifier and gets back what
    /// has been paid for.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Placement>> ListActiveForSubjectAsync(
        SubjectReference subject, DateTimeOffset asOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether somebody has paid for a placement, or it was given away. Its state cannot say: one that
    /// waits for its payment and one that waits for its day are both scheduled.
    /// </summary>
    /// <param name="placementId">The placement.</param>
    /// <param name="besides">A purchase that no longer counts, whatever its row still says.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<bool> IsPaidForAsync(
        PlacementId placementId,
        MonetizationPurchaseId? besides = null,
        CancellationToken cancellationToken = default);

    /// <summary>Active placements over many subjects at once, so a list page needs one query.</summary>
    Task<IReadOnlyList<Placement>> ListActiveForSubjectsAsync(
        MonetizationSubjectType subjectType,
        IReadOnlyCollection<Guid> subjectIds,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Placement>> ListByPurchaserAsync(
        Guid userId,
        PlacementStatus? status,
        DateTimeOffset? before,
        IReadOnlyList<Guid> excludeIds,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// How many placements are in force right now, across everybody.
    /// <para>
    /// A count rather than a page, because the dashboard wants a number and loading every active
    /// placement to length it would get slower exactly as the platform succeeded.
    /// </para>
    /// </summary>
    Task<int> CountActiveAsync(DateTimeOffset asOf, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a subject already has a placement of a kind overlapping a window.
    /// <para>
    /// Asked before a renewal extends one, because extending past another placement's start would
    /// produce the overlap the purchase path refuses.
    /// </para>
    /// </summary>
    Task<bool> HasOverlapAsync(
        SubjectReference subject,
        PlacementKind kind,
        DateWindow window,
        PlacementId? excluding,
        CancellationToken cancellationToken = default);
}
