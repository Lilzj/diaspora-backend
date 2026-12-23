using System.Collections.Concurrent;
using Diaspora.Modules.Notifications.Extensibility.Channels;

namespace Diaspora.IntegrationTests.Common;

/// <summary>The mail provider a test can read: it accepts every email and remembers it.</summary>
public sealed class RecordedEmails : IEmailSender
{
    private readonly ConcurrentQueue<EmailMessage> _sent = new();

    public bool IsConfigured => true;

    public Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        _sent.Enqueue(message);

        return Task.FromResult(EmailSendResult.Success($"recorded:{message.NotificationId:D}"));
    }

    /// <summary>Every email sent to this address, oldest first.</summary>
    public IReadOnlyList<EmailMessage> To(string address) =>
    [
        .. _sent.Where(email => email.Recipients.Any(recipient =>
            string.Equals(recipient.Address, address, StringComparison.OrdinalIgnoreCase)))
    ];
}
