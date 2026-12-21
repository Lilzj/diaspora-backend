namespace Diaspora.Application.Identity.Abstractions;

/// <summary>
/// The emails an account deletion sends, each to the account's confirmed email address (21 Dec 2026).
/// <list type="bullet">
///   <item><see cref="AccountDeletionNoticeStage.Requested"/> — the account is hidden and is erased on
///   a date, unless the member signs in before then.</item>
///   <item><see cref="AccountDeletionNoticeStage.Cancelled"/> — the member signed in, so it stays.</item>
///   <item><see cref="AccountDeletionNoticeStage.Postponed"/> — the date came while something still had
///   to be settled: what it is, and the next date.</item>
///   <item><see cref="AccountDeletionNoticeStage.Completed"/> — the account was erased.</item>
/// </list>
/// <para>
/// Modelled on the phone change's notices (<see cref="IPhoneChangeMailer"/>) rather than sent through
/// the notification pipeline: these are about the account itself, so they cannot be muted, and the
/// last one goes to an address the account no longer holds. The caller notes the address before the
/// erasure removes it.
/// </para>
/// <para>
/// Answers true when the provider accepted the message, and never logs the address.
/// </para>
/// </summary>
public interface IAccountDeletionMailer
{
    /// <summary>False until an email transport is configured. The notices are skipped then.</summary>
    bool IsConfigured { get; }

    Task<bool> SendNoticeAsync(AccountDeletionNotice notice, CancellationToken cancellationToken = default);
}

public enum AccountDeletionNoticeStage
{
    Requested = 0,
    Cancelled = 1,
    Postponed = 2,
    Completed = 3
}

public sealed record AccountDeletionNotice
{
    /// <summary>The account's confirmed email address, which the notice is sent to.</summary>
    public required string Address { get; init; }

    public required AccountDeletionNoticeStage Stage { get; init; }

    /// <summary>
    /// When the account is erased. Set on a <see cref="AccountDeletionNoticeStage.Requested"/> notice,
    /// and on a <see cref="AccountDeletionNoticeStage.Postponed"/> one, where it is the next try.
    /// </summary>
    public DateTimeOffset? DeletesOn { get; init; }

    /// <summary>
    /// What must be settled first, a sentence each. Set on a
    /// <see cref="AccountDeletionNoticeStage.Postponed"/> notice.
    /// </summary>
    public IReadOnlyList<string> Outstanding { get; init; } = [];

    public string? Language { get; init; }
}
