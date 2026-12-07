using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Identity.V1.Events;

/// <summary>
/// Signing in to a member's account was paused after repeated wrong passwords (7 Dec 2026).
/// <para>
/// Published so the member is told. The sign-in screen cannot tell them: it gives every refusal the
/// same answer, so that it says nothing about which addresses are registered or whether a guess was
/// right. This reaches only the account's owner, so it can say plainly what happened.
/// </para>
/// <para>
/// Published once per lockout, by the wrong password that started it. Nothing tried during a lockout
/// is recorded, so a guess every few seconds does not become a message every few seconds.
/// </para>
/// </summary>
public sealed record UserSignInPausedIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    /// <summary>How many wrong passwords in a row started the lockout.</summary>
    public required int FailedAttempts { get; init; }

    /// <summary>When the wrong password that started it was tried.</summary>
    public required DateTimeOffset PausedAt { get; init; }

    /// <summary>When signing in opens again.</summary>
    public required DateTimeOffset PausedUntil { get; init; }
}
