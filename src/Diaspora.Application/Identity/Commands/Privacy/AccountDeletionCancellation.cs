using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Models;
using Diaspora.Domain.Identity.Security;
using Diaspora.Domain.Identity.Users;
using Microsoft.Extensions.Logging;

namespace Diaspora.Application.Identity.Commands.Privacy;

/// <summary>
/// What cancelling a waiting deletion records and sends, shared by the two routes that sign a member
/// in: the password, and the code that confirms a phone (21 Dec 2026). Written once so the two cannot
/// tell the member different things.
/// </summary>
public static class AccountDeletionCancellation
{
    /// <summary>The security event, staged before the sign-in's own save.</summary>
    public static SecurityEventDraft Event(User user, DateTimeOffset? scheduledFor, string how)
    {
        ArgumentNullException.ThrowIfNull(user);

        return new SecurityEventDraft
        {
            UserId = user.Id,
            Type = SecurityEventType.AccountDeletionCancelled,
            Severity = SecurityEventSeverity.Notice,
            Description = scheduledFor is { } due
                ? $"{how} during the wait; the deletion due on {AccountDeletionWords.Day(due)} is cancelled."
                : $"{how} during the wait; the deletion is cancelled."
        };
    }

    /// <summary>
    /// Tells the account's confirmed address, after the save. Never an unconfirmed one, and never in
    /// place of the save: a sign-in the member did not make is what this notice exists to report.
    /// </summary>
    public static async Task NoticeAsync(
        User user, IAccountDeletionMailer mailer, ILogger logger, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(mailer);
        ArgumentNullException.ThrowIfNull(logger);

        if (!user.IsEmailVerified || !mailer.IsConfigured)
        {
            return;
        }

        var noticed = await mailer.SendNoticeAsync(new AccountDeletionNotice
        {
            Address = user.Email!.Value,
            Stage = AccountDeletionNoticeStage.Cancelled,
            Language = user.PreferredLanguage.Value
        }, cancellationToken);

        if (!noticed)
        {
            logger.LogWarning(
                "The deletion-cancelled notice to the email address of {UserId} was not accepted.", user.Id.Value);
        }
    }
}
