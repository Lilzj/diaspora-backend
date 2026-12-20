using Diaspora.Application.Identity.Abstractions;

namespace Diaspora.Infrastructure.Identity.EmailVerification;

/// <summary>
/// The default: no email transport, so a phone change sends no notices. Unlike the email change,
/// the change itself still goes ahead, because its proof is the code texted to the new number. The
/// email adapter replaces this on last-registration-wins once a provider is configured.
/// </summary>
public sealed class UnconfiguredPhoneChangeMailer : IPhoneChangeMailer
{
    public bool IsConfigured => false;

    public Task<bool> SendNoticeAsync(PhoneChangeNotice notice, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);
}
