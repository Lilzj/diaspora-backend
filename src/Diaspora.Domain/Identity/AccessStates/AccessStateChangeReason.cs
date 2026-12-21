namespace Diaspora.Domain.Identity.AccessStates;

/// <summary>
/// Why an access state changed. Recorded on the state-change domain event so the
/// audit trail explains every movement on the ladder, not just that it happened.
/// </summary>
public enum AccessStateChangeReason
{
    Registration = 0,
    PhoneVerified = 1,
    VerificationRequested = 2,
    VerificationReviewStarted = 3,
    TrustDecisionGranted = 4,
    TrustDecisionRejected = 5,
    TrustRevoked = 6,
    ModerationSuspension = 7,
    ModerationReinstatement = 8,
    SecurityLock = 9,
    AccountRecovery = 10,
    AccountDisabled = 11,
    AccountReactivated = 12,

    /// <summary>
    /// The account was closed because the member's deletion came due and it was erased (21 Dec 2026).
    /// <para>
    /// Its own reason rather than <see cref="AccountDisabled"/>, because the two are told apart
    /// downstream. A closure by staff is a restriction the member is told about and may appeal; an
    /// erasure is what the member asked for, and the notice for a closure ("Disabled… appeal") sent to
    /// an address that no longer belongs to anybody would be wrong twice over.
    /// </para>
    /// </summary>
    AccountErased = 13
}
