using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Policies;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Marketplace.Domain.ValueObjects;

/// <summary>
/// A projection of what Trust decided, held so a card can render a badge without a second read.
/// <para>
/// <b>Nothing in this module may construct a <see cref="ListingVerificationState.Verified"/> mark
/// except from a Trust outcome.</b> The factories below are the only way to make one, and <c>Verified</c>
/// is called with what Trust decided: from its integration events, or from a check it had approved before
/// a seller asked for one (24 Dec 2026). That is the shape of "Marketplace never owns Trust data": the
/// state is here for rendering and filtering, and the decision is somewhere else entirely.
/// </para>
/// <para>
/// <b><see cref="ChangedAt"/> is persisted because the staleness guard is only as durable as the
/// timestamp it compares against.</b> Trust delivery is at-least-once and unordered, so a delayed
/// redelivery of an old refusal must not replace what Trust has decided since.
/// </para>
/// <para>
/// <b>It names one check, and a page may have passed several (24 Dec 2026).</b> A verified mark therefore says that one
/// of them stands, and goes with the last. Trust is asked which that is.
/// </para>
/// <para>
/// <b>A seller can only take the badge off,</b> by trading as another type, or under a name that nobody has read yet
/// (24 Dec 2026).
/// </para>
/// <para>
/// The factories are properties or methods returning fresh instances rather than cached statics:
/// an owned instance shared between two aggregates in one <c>DbContext</c> is tracked against
/// whichever owner EF saw first, and the second silently writes nulls into NOT NULL columns.
/// </para>
/// </summary>
public sealed class ListingTrustMark : ValueObject
{
    private ListingTrustMark(
        ListingVerificationState state,
        Guid? verificationId,
        string? badge,
        string? reason,
        DateTimeOffset? verifiedAt,
        DateTimeOffset? changedAt)
    {
        State = state;
        VerificationId = verificationId;
        Badge = badge;
        Reason = reason;
        VerifiedAt = verifiedAt;
        ChangedAt = changedAt;
    }

    private ListingTrustMark() { }

    public ListingVerificationState State { get; private set; }

    /// <summary>Trust's case: the one that is open, the one the badge rests on, or the last one decided.</summary>
    public Guid? VerificationId { get; private set; }

    /// <summary>Trust's badge label. Rendered, never interpreted.</summary>
    public string? Badge { get; private set; }

    /// <summary>Why Trust refused or withdrew. Shown to the owner, never to buyers.</summary>
    public string? Reason { get; private set; }

    public DateTimeOffset? VerifiedAt { get; private set; }

    /// <summary>When Trust decided, which the staleness guard compares. While a case is open, when the seller asked.</summary>
    public DateTimeOffset? ChangedAt { get; private set; }

    /// <summary>Never claimed.</summary>
    public static ListingTrustMark None =>
        new(ListingVerificationState.None, null, null, null, null, null);

    public bool IsVerified => State == ListingVerificationState.Verified;

    /// <summary>Whether this is the case it names. A page without one names none (24 Dec 2026).</summary>
    public bool Names(Guid? verificationId) => verificationId is not null && VerificationId == verificationId;

    /// <summary>
    /// Whether this is later news than a decision on that case. A pending mark holds the moment of asking and not
    /// of a decision, so no decision on its own case is ever older than it, and one on any other always is
    /// (24 Dec 2026): Trust opens a case only once the last one is decided.
    /// </summary>
    public bool IsNewerThan(Guid? verificationId, DateTimeOffset decidedAt) =>
        State == ListingVerificationState.Pending ? VerificationId != verificationId : ChangedAt > decidedAt;

    public static ListingTrustMark Pending(DateTimeOffset now, Guid? verificationId) =>
        new(ListingVerificationState.Pending, verificationId, null, null, null, now);

    /// <summary>Only ever what Trust decided. See the class summary.</summary>
    public static ListingTrustMark Verified(
        Guid? verificationId, string? badge, DateTimeOffset decidedAt) =>
        new(ListingVerificationState.Verified,
            verificationId,
            Clamp(badge, MarketplacePersistenceLimits.Badge),
            null,
            decidedAt,
            decidedAt);

    public static ListingTrustMark Rejected(
        Guid? verificationId, string? reason, DateTimeOffset decidedAt) =>
        new(ListingVerificationState.Rejected,
            verificationId,
            null,
            Clamp(reason, MarketplacePersistenceLimits.Reason),
            null,
            decidedAt);

    public static ListingTrustMark Revoked(
        Guid? verificationId, string? reason, DateTimeOffset decidedAt) =>
        new(ListingVerificationState.Revoked,
            verificationId,
            null,
            Clamp(reason, MarketplacePersistenceLimits.Reason),
            null,
            decidedAt);

    /// <summary>
    /// Nothing stands and nothing is open: the check ran out, only part of it was approved, or the seller let go of the
    /// badge. The case is kept where Trust may still say more about it.
    /// </summary>
    public static ListingTrustMark Cleared(
        Guid? verificationId, string? reason, DateTimeOffset decidedAt) =>
        new(ListingVerificationState.None,
            verificationId,
            null,
            Clamp(reason, MarketplacePersistenceLimits.Reason),
            null,
            decidedAt);

    private static string? Clamp(string? value, int maximum)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();

        return trimmed.Length > maximum ? trimmed[..maximum] : trimmed;
    }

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
