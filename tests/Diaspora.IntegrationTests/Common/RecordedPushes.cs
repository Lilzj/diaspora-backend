using System.Collections.Concurrent;
using Diaspora.Modules.Notifications.Extensibility.Channels;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The push provider a test can read: it accepts every push and remembers it.
/// </summary>
public sealed class RecordedPushes : IPushNotificationSender
{
    private readonly ConcurrentQueue<PushMessage> _sent = new();

    public bool IsConfigured => true;

    public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        _sent.Enqueue(message);

        return Task.FromResult(PushSendResult.Success($"recorded:{message.NotificationId:D}"));
    }

    /// <summary>Every push sent to the phone that registered this token, oldest first.</summary>
    public IReadOnlyList<PushMessage> To(string token) =>
        [.. _sent.Where(push => push.Endpoints.Any(endpoint => endpoint.Address == token))];
}
