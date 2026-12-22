namespace Diaspora.Modules.Housing.Contracts.V1.Responses;

/// <summary>
/// What Trust has said, as far as this reader may know. Read from the cached mark; nothing in
/// Housing writes it.
/// </summary>
public sealed record HousingTrustResponse
{
    /// <summary>
    /// Unverified or Verified. The landlord and staff may also read Pending, Rejected or Revoked, which
    /// everybody else is told as Unverified.
    /// </summary>
    public required string State { get; init; }

    public required bool IsVerified { get; init; }

    /// <summary>The badge Trust granted, verbatim. Housing never invents one.</summary>
    public string? Badge { get; init; }

    /// <summary>
    /// When that was decided, or asked while it is Pending. Anybody but the landlord and staff is told only
    /// the date of a badge that stands.
    /// </summary>
    public DateTimeOffset? DecidedAt { get; init; }
}
