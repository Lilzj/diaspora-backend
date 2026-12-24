using Diaspora.Application.Identity.Abstractions;
using Diaspora.Domain.Identity.Erasure;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.ValueObjects;

namespace Diaspora.Application.Identity.Services;

/// <summary>
/// Whether an email address or a phone number belonged to somebody who may not come back yet (owner's decision 6,
/// 23 Dec 2026).
/// <para>
/// Asked wherever an address or a number is put on an account, right after "does somebody else have it": when an account
/// is made, when an address or a number is changed, and when an account without an address gets one. Asked of the value
/// object and not of what was typed, so capitals and spaces make no difference.
/// </para>
/// <para>
/// <b>It does not look at anybody who has an account.</b> Somebody who already moved to such an address keeps it. What it
/// refuses is a new use of one.
/// </para>
/// </summary>
public sealed class BannedContactCheck
{
    private readonly IBannedContacts _contacts;
    private readonly IContactFingerprinter _fingerprints;
    private readonly IClock _clock;

    public BannedContactCheck(IBannedContacts contacts, IContactFingerprinter fingerprints, IClock clock)
    {
        _contacts = contacts;
        _fingerprints = fingerprints;
        _clock = clock;
    }

    public Task<bool> HoldsAsync(EmailAddress address, CancellationToken cancellationToken = default) =>
        HoldsAsync(_fingerprints.Of(address), cancellationToken);

    public Task<bool> HoldsAsync(PhoneNumber number, CancellationToken cancellationToken = default) =>
        HoldsAsync(_fingerprints.Of(number), cancellationToken);

    private Task<bool> HoldsAsync(string fingerprint, CancellationToken cancellationToken) =>
        _contacts.HoldsAsync(fingerprint, BannedContact.DayOf(_clock.UtcNow), cancellationToken);
}
