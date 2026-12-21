using Diaspora.Application.Identity.Abstractions;

namespace Diaspora.Infrastructure.Identity.EmailVerification;

/// <summary>
/// The default: no email transport, so a deletion sends no notices. The deletion itself still goes
/// ahead, and the app shows its date; the email adapter replaces this on last-registration-wins once a
/// provider is configured.
/// </summary>
public sealed class UnconfiguredAccountDeletionMailer : IAccountDeletionMailer
{
    public bool IsConfigured => false;

    public Task<bool> SendNoticeAsync(AccountDeletionNotice notice, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}
