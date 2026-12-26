using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Policies;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Housing.Domain.ValueObjects;

/// <summary>
/// What Trust has said, cached where Housing can read it without asking.
/// <para>
/// <b>Every field here is written by a Trust outcome and by nothing else.</b> There is no
/// constructor a handler can reach that produces a verified mark, and that is the point: a module
/// that could mark its own landlords verified would be the platform vouching for whoever asked.
/// The only path to <see cref="HousingVerificationState.Verified"/> is <see cref="FromOutcome"/>,
/// called from the Trust integration-event handler, and with a check that Trust had approved before a landlord
/// asked for one (24 Dec 2026).
/// </para>
/// <para>
/// <b>It names one check, and a page may have passed several (24 Dec 2026).</b> A verified mark therefore says that one
/// of them stands, and goes with the last. Trust is asked which that is.
/// </para>
/// <para>
/// <b>A landlord writes here in one way: a new name takes the badge off</b> until a person has read it (24 Dec 2026).
/// </para>
/// <para>
/// <b>It is a cache and it is allowed to be stale, but only in the safe direction.</b> A
/// revocation arrives as an event and clears the mark; between Trust's decision and the event's
/// delivery the platform may still show a badge for a second or two. What it will never do is show
/// one Trust never granted.
/// </para>
/// </summary>
public sealed class HousingTrustMark : ValueObject
{
    private HousingTrustMark(
        HousingVerificationState state,
        Guid? verificationId,
        string? badge,
        DateTimeOffset? decidedAt,
        string? reason)
    {
        State = state;
        VerificationId = verificationId;
        Badge = badge;
        DecidedAt = decidedAt;
        Reason = reason;
    }

    private HousingTrustMark() { }

    public HousingVerificationState State { get; private set; }

    /// <summary>Trust's case: the one that is open, the one the badge rests on, or the last one decided.</summary>
    public Guid? VerificationId { get; private set; }

    /// <summary>The badge Trust granted, verbatim. Housing never invents one.</summary>
    public string? Badge { get; private set; }

    /// <summary>When Trust decided. While a case is open, when Housing asked.</summary>
    public DateTimeOffset? DecidedAt { get; private set; }

    /// <summary>Trust's own words, passed through so a claimant can fix what was wrong.</summary>
    public string? Reason { get; private set; }

    /// <summary>Whether the platform will show a badge for this.</summary>
    public bool IsVerified => State == HousingVerificationState.Verified;

    /// <summary>Whether a case is open, as far as Housing has heard.</summary>
    public bool IsPending => State == HousingVerificationState.Pending;

    /// <summary>Whether this is the case it names. A page without one names none (24 Dec 2026).</summary>
    public bool Names(Guid? verificationId) => verificationId is not null && VerificationId == verificationId;

    /// <summary>
    /// Whether this is later news than a decision on that case. A pending mark holds the moment of asking and not
    /// of a decision, so no decision on its own case is ever older than it, and one on any other always is
    /// (24 Dec 2026): Trust opens a case only once the last one is decided.
    /// </summary>
    public bool IsNewerThan(Guid? verificationId, DateTimeOffset decidedAt) =>
        IsPending ? VerificationId != verificationId : DecidedAt > decidedAt;

    /// <summary>
    /// Never verified.
    /// <para>
    /// A fresh instance per access. This is an owned type, and a shared static instance assigned
    /// to two aggregates makes EF write nulls into one of them.
    /// </para>
    /// </summary>
    public static HousingTrustMark Unverified =>
        new(HousingVerificationState.Unverified, null, null, null, null);

    /// <summary>Records that a claim has been lodged with Trust.</summary>
    public static HousingTrustMark Submitted(Guid verificationId, DateTimeOffset submittedAt) =>
        new(HousingVerificationState.Pending, verificationId, null, submittedAt, null);

    /// <summary>Applies Trust's decision. The only route to a verified mark.</summary>
    public static HousingTrustMark FromOutcome(
        HousingVerificationState state,
        Guid? verificationId,
        string? badge,
        DateTimeOffset decidedAt,
        string? reason) =>
        new(state,
            verificationId,
            Clamp(badge, HousingLimits.MaxDisplayName),
            decidedAt,
            Clamp(reason, HousingLimits.MaxNoteLength));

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
        yield return DecidedAt;
        yield return Reason;
    }
}
