using Diaspora.Domain.Identity.AccessStates;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Trust;

/// <summary>
/// A verdict delivered to Identity by the Trust &amp; Verification Engine (Phase B3).
/// <para>
/// This type is the whole contract between the two subsystems. Identity accepts the
/// outcome and moves the access state; it does not know what evidence was weighed,
/// what residency rules applied, or how reputation was scored.
/// </para>
/// </summary>
public sealed class TrustDecision : ValueObject
{
    public const int MaxReasonLength = 512;

    /// <summary>What it takes to be verified, in order: to ask, to be looked at, and to be told yes.</summary>
    private static readonly AccessState[] Climb =
    [
        AccessState.VerificationPending,
        AccessState.VerificationUnderReview,
        AccessState.Verified
    ];

    public TrustDecisionOutcome Outcome { get; }
    public string? Reason { get; }

    /// <summary>Who or what issued the decision — a reviewer id, or an automated policy name.</summary>
    public string? DecidedBy { get; }

    public DateTimeOffset DecidedAt { get; }

    private TrustDecision(TrustDecisionOutcome outcome, string? reason, string? decidedBy, DateTimeOffset decidedAt)
    {
        Outcome = outcome;
        Reason = reason;
        DecidedBy = decidedBy;
        DecidedAt = decidedAt;
    }

    public static TrustDecision Create(
        TrustDecisionOutcome outcome,
        DateTimeOffset decidedAt,
        string? reason = null,
        string? decidedBy = null)
    {
        var trimmedReason = string.IsNullOrWhiteSpace(reason)
            ? null
            : reason.Trim()[..Math.Min(reason.Trim().Length, MaxReasonLength)];

        return new TrustDecision(outcome, trimmedReason, decidedBy?.Trim(), decidedAt);
    }

    /// <summary>
    /// The rungs this verdict takes a member through, in order, starting from the one they stand on. Empty
    /// when it leaves them where they are.
    /// <para>
    /// Whether each step is allowed is not decided here: the account checks them against
    /// <see cref="AccessStateTransitions"/>, as it does every other move.
    /// </para>
    /// </summary>
    public IReadOnlyList<AccessState> StepsFrom(AccessState rung)
    {
        ArgumentNullException.ThrowIfNull(rung);

        return Outcome switch
        {
            TrustDecisionOutcome.Submitted => [AccessState.VerificationPending],
            TrustDecisionOutcome.UnderReview => [AccessState.VerificationUnderReview],

            // An approval is also the asking and the review, so it reaches somebody nobody put on those rungs.
            // A reviewer approves straight from the queue, and staff give back what a mistake took with an
            // approval that still stands. A repeat finds nothing left to climb, and is not a refusal: it is how
            // a repair re-sends an approval without first knowing whether it arrived.
            TrustDecisionOutcome.Granted => [.. Climb.Where(step => step.Id > rung.Id)],
            TrustDecisionOutcome.Rejected or TrustDecisionOutcome.Revoked => [AccessState.LimitedAccess],
            TrustDecisionOutcome.Unchanged => rung.IsAwaitingTrustDecision ? [AccessState.LimitedAccess] : [],
            _ => throw Unrecognised()
        };
    }

    /// <summary>Why the account moves, when this verdict moves it.</summary>
    public AccessStateChangeReason ChangeReason => Outcome switch
    {
        TrustDecisionOutcome.Submitted => AccessStateChangeReason.VerificationRequested,
        TrustDecisionOutcome.UnderReview => AccessStateChangeReason.VerificationReviewStarted,
        TrustDecisionOutcome.Granted => AccessStateChangeReason.TrustDecisionGranted,
        TrustDecisionOutcome.Revoked => AccessStateChangeReason.TrustRevoked,
        TrustDecisionOutcome.Rejected or TrustDecisionOutcome.Unchanged => AccessStateChangeReason.TrustDecisionRejected,
        _ => throw Unrecognised()
    };

    private InvalidOperationException Unrecognised() => new($"Unrecognised trust decision outcome '{Outcome}'.");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Outcome;
        yield return Reason;
        yield return DecidedBy;
        yield return DecidedAt;
    }
}
