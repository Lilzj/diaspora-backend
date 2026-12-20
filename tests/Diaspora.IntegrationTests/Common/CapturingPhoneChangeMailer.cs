using System.Collections.Concurrent;
using Diaspora.Application.Identity.Abstractions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>One notice the phone change sent, as the test host recorded it.</summary>
public sealed record SentPhoneChangeMail(string Address, PhoneChangeNoticeStage Stage, string MaskedNewNumber);

/// <summary>
/// Records the phone-change notices instead of sending them, as <see cref="CapturedEmailChangeMail"/>
/// does for the email change. Shared by the collection, so a test reads only the addresses it made up.
/// </summary>
public sealed class CapturedPhoneChangeMail
{
    private readonly ConcurrentQueue<SentPhoneChangeMail> _sent = new();

    public void Record(SentPhoneChangeMail mail) => _sent.Enqueue(mail);

    /// <summary>Everything sent to <paramref name="address"/>, oldest first.</summary>
    public IReadOnlyList<SentPhoneChangeMail> To(string address) =>
        [.. _sent.Where(mail => string.Equals(mail.Address, address, StringComparison.OrdinalIgnoreCase))];
}

/// <summary>Test stand-in for the email adapter's phone-change mailer.</summary>
public sealed class CapturingPhoneChangeMailer : IPhoneChangeMailer
{
    private readonly CapturedPhoneChangeMail _captured;

    public CapturingPhoneChangeMailer(CapturedPhoneChangeMail captured)
    {
        _captured = captured;
    }

    public bool IsConfigured => true;

    public Task<bool> SendNoticeAsync(PhoneChangeNotice notice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notice);
        _captured.Record(new SentPhoneChangeMail(notice.Address, notice.Stage, notice.MaskedNewNumber));
        return Task.FromResult(true);
    }
}
