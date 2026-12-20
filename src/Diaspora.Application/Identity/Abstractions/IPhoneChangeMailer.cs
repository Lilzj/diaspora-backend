namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// The two emails a phone number change sends, both to the account's confirmed email address, with
/// the new number masked (20 Dec 2026).
/// <list type="bullet">
///   <item><see cref="PhoneChangeNoticeStage.Requested"/> — a change was asked for and nothing has
///   changed yet. Sent whether or not the new number is free, so it says nothing about the number.</item>
///   <item><see cref="PhoneChangeNoticeStage.Completed"/> — the number on the account is now the new one.</item>
/// </list>
/// <para>
/// Modelled on the email change's notices to the old address (<see cref="IEmailChangeMailer"/>), and
/// for the same reason: a member whose session and password were taken learns of it from somewhere
/// the taker does not control. The code itself goes by SMS to the new number, through the OTP
/// service; no email ever carries it.
/// </para>
/// <para>
/// Answers true when the provider accepted the message, and never logs an address or a number.
/// </para>
/// </summary>
public interface IPhoneChangeMailer
{
    /// <summary>False until an email transport is configured. The notices are skipped then.</summary>
    bool IsConfigured { get; }

    Task<bool> SendNoticeAsync(PhoneChangeNotice notice, CancellationToken cancellationToken = default);
}

public enum PhoneChangeNoticeStage
{
    Requested = 0,
    Completed = 1
}

public sealed record PhoneChangeNotice
{
    /// <summary>The account's confirmed email address, which the notice is sent to.</summary>
    public required string Address { get; init; }

    /// <summary>The new number with most of it hidden, e.g. <c>+44******0123</c>.</summary>
    public required string MaskedNewNumber { get; init; }

    public required PhoneChangeNoticeStage Stage { get; init; }

    /// <summary>When the code sent to the new number expires. Set on a <see cref="PhoneChangeNoticeStage.Requested"/> notice.</summary>
    public DateTimeOffset? CodeExpiresAt { get; init; }

    public string? Language { get; init; }
}
