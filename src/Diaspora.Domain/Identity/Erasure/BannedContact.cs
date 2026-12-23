using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Users;
using Diaspora.SharedKernel;

namespace Diaspora.Domain.Identity.Erasure;

/// <summary>What a fingerprint was made from.</summary>
public enum BannedContactKind
{
    Email = 0,
    Phone = 1
}

/// <summary>
/// That nobody may open an account with one email address or phone number until a certain day (owner's decision 6,
/// 23 Dec 2026).
/// <para>
/// <b>What it is for.</b> Somebody who was suspended could delete their account and be back an hour later with the same
/// address, as if nothing had happened. When such an account is erased, its address and number are kept as a
/// fingerprint: a code that says yes when the same address is typed again, and that nobody can turn back into one.
/// </para>
/// <para>
/// <b>It names nobody.</b> There is no account in it, and it keeps a day and not a time of day: the moment of an erasure
/// is on the account's own row, and an equal moment here would lead from one to the other.
/// </para>
/// </summary>
public sealed class BannedContact
{
    public const int FingerprintLength = 64;

    /// <summary>The code, which is also what a row is found by.</summary>
    public string Fingerprint { get; private set; } = string.Empty;

    public BannedContactKind Kind { get; private set; }

    /// <summary>The first day on which the address or number may be used again.</summary>
    public DateOnly EndsOn { get; private set; }

    private BannedContact() { }

    private BannedContact(string fingerprint, BannedContactKind kind, DateOnly endsOn)
    {
        Fingerprint = fingerprint;
        Kind = kind;
        EndsOn = endsOn;
    }

    public static BannedContact Until(string fingerprint, BannedContactKind kind, DateOnly endsOn)
    {
        Guard.Against.NullOrWhiteSpace(fingerprint);
        Guard.Against.MaxLength(fingerprint, FingerprintLength);

        return new BannedContact(fingerprint, kind, endsOn);
    }

    /// <summary>
    /// The same address or number, held once more. It happens when an earlier fingerprint has run out and is still
    /// there: somebody came back with it and was suspended again. The later day counts.
    /// </summary>
    public void HoldUntil(DateOnly endsOn)
    {
        if (endsOn > EndsOn)
        {
            EndsOn = endsOn;
        }
    }

    /// <summary>
    /// Until which day this member may not come back, were their account erased now. Null for everybody who is free to:
    /// that is everybody who is not suspended and whose account staff did not close.
    /// <para>
    /// <b>A suspension that ends on a date ends for this as well</b>, on that day, and never later than
    /// <paramref name="longest"/> from now. One without an end, and an account that staff closed, take the whole of it.
    /// </para>
    /// <para>
    /// <b>Not an account that is locked.</b> A lock protects a member from somebody who may have got into their account.
    /// They did nothing, and may start again.
    /// </para>
    /// </summary>
    public static DateOnly? EndFor(User user, DateTimeOffset now, TimeSpan longest)
    {
        ArgumentNullException.ThrowIfNull(user);

        // An erased account is a closed one as well. Whatever there was to hold was held when it was erased.
        if (user.IsAnonymized || user.AccountStatus is not (AccountStatus.Suspended or AccountStatus.Disabled))
        {
            return null;
        }

        var end = now.Add(longest);

        // Only while suspended: closing an account leaves the date of an earlier suspension where it was.
        if (user.AccountStatus is AccountStatus.Suspended && user.SuspendedUntil is { } until && until < end)
        {
            end = until;
        }

        var day = DayOf(end);

        return day > DayOf(now) ? day : null;
    }

    /// <summary>The day a moment falls on, by the one clock the platform uses.</summary>
    public static DateOnly DayOf(DateTimeOffset moment) => DateOnly.FromDateTime(moment.UtcDateTime);
}
