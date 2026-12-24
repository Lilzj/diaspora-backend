using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Guides.Domain.ValueObjects;

/// <summary>
/// The projection of Trust's decision about a guide.
/// <para>
/// Nothing on this type grants a badge. The aggregate moves it to <c>Pending</c> when a claim
/// goes to Trust, and every other transition is applied from a handler for a Trust integration
/// event — ADR-002's "Location owns the claim, Trust owns the proof", applied to knowledge.
/// </para>
/// <para>
/// <see cref="ChangedAt"/> carries the timestamp of the decision that produced this state, not
/// of the write that stored it. Delivery is at-least-once and unordered, so the aggregate
/// compares an incoming decision's timestamp against this one and drops the stale — without it,
/// a delayed redelivery of an old approval would silently re-verify a revoked guide.
/// </para>
/// <para>
/// <b>It names one check, and a guide may have passed several (24 Dec 2026).</b> A verified mark therefore says that
/// one of them stands, and goes with the last. Trust is asked which that is.
/// </para>
/// </summary>
public sealed class GuideTrustMark : ValueObject
{
    /// <summary>What a mark keeps of a reviewer's reason, who may write twice as much.</summary>
    public const int MaxReasonLength = 500;

    private GuideTrustMark(
        GuideVerificationState state,
        Guid? verificationId,
        string? badge,
        string? reason,
        DateTimeOffset? verifiedAt,
        DateTimeOffset? changedAt)
    {
        State = state;
        VerificationId = verificationId;
        Badge = badge;
        Reason = reason is { Length: > MaxReasonLength } ? reason[..MaxReasonLength] : reason;
        VerifiedAt = verifiedAt;
        ChangedAt = changedAt;
    }

    private GuideTrustMark() { }

    /// <summary>No claim has ever been made. What every guide starts with.</summary>
    public static GuideTrustMark None => new(GuideVerificationState.None, null, null, null, null, null);

    public GuideVerificationState State { get; private set; }

    /// <summary>Trust's case: the one that is open, the one the badge rests on, or the last one decided.</summary>
    public Guid? VerificationId { get; private set; }

    /// <summary>The badge Trust granted, when it granted one.</summary>
    public string? Badge { get; private set; }

    /// <summary>Why the mark is what it is. Shown to the author, never to readers.</summary>
    public string? Reason { get; private set; }

    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>When the decision that produced this state was made. The staleness guard.</summary>
    public DateTimeOffset? ChangedAt { get; private set; }

    /// <summary>A claim has gone to Trust and nothing has come back yet.</summary>
    public static GuideTrustMark Pending(DateTimeOffset now, Guid? verificationId = null) =>
        new(GuideVerificationState.Pending, verificationId, null, null, null, now);

    /// <summary>Trust said yes. Reachable only from a Trust integration event handler.</summary>
    public static GuideTrustMark Verified(
        Guid? verificationId, string? badge, DateTimeOffset verifiedAt) =>
        new(GuideVerificationState.Verified, verificationId, badge, null, verifiedAt, verifiedAt);

    /// <summary>Trust took it back. The reason is for the author.</summary>
    public static GuideTrustMark Revoked(
        Guid? verificationId, string? reason, DateTimeOffset revokedAt) =>
        new(GuideVerificationState.Revoked, verificationId, null, reason, null, revokedAt);

    /// <summary>
    /// Trust said no, or approved only part of it, or the claim lapsed. Back to nothing, with the reason kept.
    /// The case is kept too, because Trust can still approve it: the rest of it, or all of it on appeal.
    /// </summary>
    public static GuideTrustMark Cleared(
        Guid? verificationId, string? reason, DateTimeOffset clearedAt) =>
        new(GuideVerificationState.None, verificationId, null, reason, null, clearedAt);

    /// <summary>
    /// Whether this is later news than a decision on that case, or that decision itself. A pending mark holds the moment
    /// of asking and not of a decision, so no decision on its own case is ever older than it, and one on any other
    /// always is (24 Dec 2026): Trust opens a case only once the last one is decided.
    /// </summary>
    public bool IsNewerThan(Guid? verificationId, DateTimeOffset decidedAt) =>
        State == GuideVerificationState.Pending ? VerificationId != verificationId : ChangedAt >= decidedAt;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return State;
        yield return VerificationId;
        yield return Badge;
        yield return Reason;
        yield return VerifiedAt;
        yield return ChangedAt;
    }
}
