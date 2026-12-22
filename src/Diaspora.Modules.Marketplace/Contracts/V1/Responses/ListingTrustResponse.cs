namespace Diaspora.Modules.Marketplace.Contracts.V1.Responses;

/// <summary>
/// Trust's verdict on a listing, projected.
/// <para>
/// How a check stands, and <see cref="Reason"/>, are for the owner and staff. A refusal is how the
/// claimant learns what was wrong; rendering it to a buyer would publish "we did not believe this
/// seller" against a listing whose paperwork was simply late. A buyer reads a current grant or nothing.
/// </para>
/// </summary>
public sealed record ListingTrustResponse
{
    /// <summary>
    /// <c>None</c>, <c>Pending</c>, <c>Verified</c>, <c>Rejected</c> or <c>Revoked</c>. A buyer gets
    /// <c>Verified</c> or <c>None</c>, so <c>None</c> says nothing is proven, not that nobody asked.
    /// </summary>
    public required string State { get; init; }

    public required bool IsVerified { get; init; }

    /// <summary>Trust's badge label. Rendered, never interpreted.</summary>
    public string? Badge { get; init; }

    /// <summary>Why Trust refused or withdrew. For the owner and staff.</summary>
    public string? Reason { get; init; }

    public DateTimeOffset? VerifiedAt { get; init; }
}
