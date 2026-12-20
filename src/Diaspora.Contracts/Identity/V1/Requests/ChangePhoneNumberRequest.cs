namespace Diaspora.Contracts.Identity.V1.Requests;

/// <summary>
/// Asks to move the account to <see cref="PhoneNumber"/>. Nothing changes until the code sent there
/// is confirmed with <see cref="ConfirmPhoneNumberChangeRequest"/>.
/// </summary>
public sealed record ChangePhoneNumberRequest
{
    /// <summary>The new number, in international form, for example <c>+447700900123</c>.</summary>
    public string? PhoneNumber { get; init; }

    /// <summary>
    /// The member's password. Required: a session alone must not be enough to move the number that
    /// step-up and recovery codes are sent to.
    /// </summary>
    public string? CurrentPassword { get; init; }
}

/// <summary>The code texted to the new number, and that number again.</summary>
public sealed record ConfirmPhoneNumberChangeRequest
{
    /// <summary>The new number, as it was sent to <c>POST /auth/phone/change</c>.</summary>
    public string? PhoneNumber { get; init; }

    /// <summary>The six-digit code texted to it.</summary>
    public string? Code { get; init; }
}
