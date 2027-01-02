namespace Diaspora.Contracts.Identity.V1.Requests;

/// <summary>
/// Redeems a step-up code and binds the grant it earns to the calling session (BSEC-007).
/// <para>
/// The scope is the one the code was asked for. Its text names what it is for, and it confirms that
/// and nothing else; what it earns is a grant for that scope.
/// </para>
/// </summary>
public sealed record CompleteStepUpRequest
{
    public required string Scope { get; init; }

    public required string Code { get; init; }
}
