using System.Collections.Concurrent;
using Diaspora.Application.Identity.Abstractions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Records the account deletion notices instead of sending them, as <see cref="CapturedPhoneChangeMail"/>
/// does for the phone change. Shared by the collection, so a test reads only the addresses it made up.
/// </summary>
public sealed class CapturedAccountDeletionMail
{
    private readonly ConcurrentQueue<AccountDeletionNotice> _sent = new();

    public void Record(AccountDeletionNotice notice) => _sent.Enqueue(notice);

    /// <summary>Everything sent to <paramref name="address"/>, oldest first.</summary>
    public IReadOnlyList<AccountDeletionNotice> To(string address) =>
        [.. _sent.Where(notice => string.Equals(notice.Address, address, StringComparison.OrdinalIgnoreCase))];
}

/// <summary>Test stand-in for the email adapter's account deletion mailer.</summary>
public sealed class CapturingAccountDeletionMailer : IAccountDeletionMailer
{
    private readonly CapturedAccountDeletionMail _captured;

    public CapturingAccountDeletionMailer(CapturedAccountDeletionMail captured)
    {
        _captured = captured;
    }

    public bool IsConfigured => true;

    public Task<bool> SendNoticeAsync(AccountDeletionNotice notice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notice);
        _captured.Record(notice);
        return Task.FromResult(true);
    }
}
