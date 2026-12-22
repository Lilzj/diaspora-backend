using System.Collections.Concurrent;
using Diaspora.Modules.Notifications.Extensibility.Channels;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// The push provider a test can read: it accepts every push and remembers it, unless it is told to fail.
/// </summary>
public sealed class RecordedPushes : IPushNotificationSender
{
    private readonly ConcurrentQueue<PushMessage> _sent = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource?> _failures = new(StringComparer.Ordinal);

    public bool IsConfigured => true;

    public Task<PushSendResult> SendAsync(PushMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        foreach (var endpoint in message.Endpoints)
        {
            if (!_failures.TryRemove(endpoint.Address, out var server))
            {
                continue;
            }

            if (server is null)
            {
                return Task.FromResult(PushSendResult.Failure("Unavailable"));
            }

            _sent.Enqueue(message);
            server.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
        }

        _sent.Enqueue(message);

        return Task.FromResult(PushSendResult.Success($"recorded:{message.NotificationId:D}"));
    }

    /// <summary>The provider cannot take the next push to this phone.</summary>
    public void RefuseNextTo(string token) => _failures[token] = null;

    /// <summary>The next push to this phone goes out, and the server stops before it can write that down.</summary>
    public void StopServerAfterNextTo(string token, CancellationTokenSource server) => _failures[token] = server;

    /// <summary>Every push sent to the phone that registered this token, oldest first.</summary>
    public IReadOnlyList<PushMessage> To(string token) =>
        [.. _sent.Where(push => push.Endpoints.Any(endpoint => endpoint.Address == token))];
}
