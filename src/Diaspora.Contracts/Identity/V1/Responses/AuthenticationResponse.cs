namespace Diaspora.Contracts.Identity.V1.Responses;

/// <summary>
/// The single payload every successful authentication returns: who you are, what you
/// can reach, and the tokens to reach it with.
/// <para>
/// The access decision travels with the tokens so a client never has to infer where to
/// send the member from the raw access state.
/// </para>
/// </summary>
public sealed record AuthenticationResponse
{
    public required TokenPairResponse Tokens { get; init; }

    public required UserProfileResponse User { get; init; }

    public required AccessDecisionResponse Access { get; init; }

    public required Guid SessionId { get; init; }

    /// <summary>
    /// Set when this sign-in cancelled a deletion the member had asked for (21 Dec 2026), and null on
    /// every other one. Signing in during the wait is how an account is kept, so the app says so once.
    /// </summary>
    public AccountDeletionCancelledResponse? DeletionCancelled { get; init; }
}

/// <summary>A deletion that signing in cancelled.</summary>
public sealed record AccountDeletionCancelledResponse
{
    /// <summary>When the account would have been erased.</summary>
    public required DateTimeOffset WasScheduledFor { get; init; }

    /// <summary>What to tell the member.</summary>
    public required string Message { get; init; }
}
