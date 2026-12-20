namespace Diaspora.Contracts.Identity.V1.Responses;

/// <summary>
/// The phone number on a member's account and whether they have proved they hold it (20 Dec 2026).
/// <para>
/// The number is masked, as on <see cref="UserProfileResponse"/>: the raw value is never echoed back
/// over the wire.
/// </para>
/// </summary>
public sealed record PhoneIdentityResponse
{
    /// <summary>The number on the account, masked, for example <c>+44******0123</c>.</summary>
    public required string PhoneNumber { get; init; }

    public required bool IsVerified { get; init; }

    /// <summary>When the number on the account was proved; null if it never was.</summary>
    public DateTimeOffset? VerifiedAt { get; init; }
}
