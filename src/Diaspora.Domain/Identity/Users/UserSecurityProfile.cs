using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Users;

/// <summary>
/// The security metadata carried by every account: failed sign-in counters, the
/// self-healing lockout window, and password/verification timestamps.
/// <para>
/// Immutable — each mutation returns a replacement, which keeps the aggregate's
/// state transitions explicit and makes the type trivially testable.
/// </para>
/// </summary>
public sealed class UserSecurityProfile : ValueObject
{
    public int FailedLoginAttempts { get; }
    public DateTimeOffset? LastFailedLoginAt { get; }
    public DateTimeOffset? LockoutEndsAt { get; }
    public DateTimeOffset? PasswordChangedAt { get; }
    public DateTimeOffset? PhoneVerifiedAt { get; }
    public DateTimeOffset? EmailVerifiedAt { get; }
    public bool RequiresPasswordChange { get; }

    /// <summary>
    /// Incremented whenever every token in existence must stop working — a password
    /// reset, a hard lock, or a "revoke all sessions". Access tokens carry this value,
    /// so a stale token fails validation without a database round trip.
    /// </summary>
    public int SecurityStamp { get; }

    private UserSecurityProfile(
        int failedLoginAttempts,
        DateTimeOffset? lastFailedLoginAt,
        DateTimeOffset? lockoutEndsAt,
        DateTimeOffset? passwordChangedAt,
        DateTimeOffset? phoneVerifiedAt,
        DateTimeOffset? emailVerifiedAt,
        bool requiresPasswordChange,
        int securityStamp)
    {
        FailedLoginAttempts = failedLoginAttempts;
        LastFailedLoginAt = lastFailedLoginAt;
        LockoutEndsAt = lockoutEndsAt;
        PasswordChangedAt = passwordChangedAt;
        PhoneVerifiedAt = phoneVerifiedAt;
        EmailVerifiedAt = emailVerifiedAt;
        RequiresPasswordChange = requiresPasswordChange;
        SecurityStamp = securityStamp;
    }

    public static UserSecurityProfile Initial(DateTimeOffset now) =>
        new(0, null, null, now, null, null, false, 1);

    /// <summary>
    /// Whether signing in is paused. It pauses new sign-ins only: a session already open carries on
    /// (see <c>User.EnsureCanAuthenticate</c>).
    /// </summary>
    public bool IsLockedOut(DateTimeOffset now) => LockoutEndsAt is { } ends && ends > now;

    /// <summary>
    /// Records a wrong password. The <paramref name="maxAttempts"/>-th in a row starts a temporary
    /// lockout of <paramref name="lockoutDuration"/>; the access state is untouched.
    /// <para>
    /// <b>Nothing tried during a lockout changes it</b> (7 Dec 2026). Each wrong password used to
    /// restart the fifteen minutes, so a member trying to remember their password kept pushing the
    /// end back without being told, and anybody who knew their address could hold it shut with one
    /// guess every quarter of an hour. Sign-in no longer checks a password during a lockout, so this
    /// is reached then only by mistake, and it changes nothing when it is.
    /// </para>
    /// <para>
    /// <b>A run of wrong passwords ends once it has been quiet for as long as a lockout lasts</b> —
    /// which is also exactly when a lockout it started ends. The count used to survive both, so
    /// after a lockout one more slip started another, and four slips a month ago counted towards
    /// today. A successful sign-in still ends a run at once.
    /// </para>
    /// </summary>
    public UserSecurityProfile RecordFailedLogin(DateTimeOffset now, int maxAttempts, TimeSpan lockoutDuration)
    {
        if (IsLockedOut(now))
        {
            return this;
        }

        var runContinues = LastFailedLoginAt is { } last && now - last < lockoutDuration;
        var attempts = (runContinues ? FailedLoginAttempts : 0) + 1;
        var lockoutEnds = attempts >= maxAttempts ? now.Add(lockoutDuration) : LockoutEndsAt;

        return new UserSecurityProfile(
            attempts, now, lockoutEnds, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);
    }

    public UserSecurityProfile ClearFailedLogins() =>
        new(0, LastFailedLoginAt, null, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);

    public UserSecurityProfile WithPasswordChanged(DateTimeOffset now) =>
        new(0, LastFailedLoginAt, null, now,
            PhoneVerifiedAt, EmailVerifiedAt, false, SecurityStamp + 1);

    public UserSecurityProfile WithPhoneVerified(DateTimeOffset now) =>
        new(0, LastFailedLoginAt, null, PasswordChangedAt,
            now, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);

    public UserSecurityProfile WithEmailVerified(DateTimeOffset now) =>
        new(FailedLoginAttempts, LastFailedLoginAt, LockoutEndsAt, PasswordChangedAt,
            PhoneVerifiedAt, now, RequiresPasswordChange, SecurityStamp);

    /// <summary>
    /// Forgets that an address was proven. Called whenever the address changes: a verification
    /// belongs to the address that received the link, never to whatever replaced it.
    /// </summary>
    public UserSecurityProfile WithEmailUnverified() =>
        new(FailedLoginAttempts, LastFailedLoginAt, LockoutEndsAt, PasswordChangedAt,
            PhoneVerifiedAt, null, RequiresPasswordChange, SecurityStamp);

    public UserSecurityProfile WithPasswordChangeRequired() =>
        new(FailedLoginAttempts, LastFailedLoginAt, LockoutEndsAt, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, true, SecurityStamp);

    public UserSecurityProfile WithLockout(DateTimeOffset until) =>
        new(FailedLoginAttempts, LastFailedLoginAt, until, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);

    /// <summary>
    /// Invalidates every access token issued so far.
    /// </summary>
    public UserSecurityProfile WithRotatedSecurityStamp() =>
        new(FailedLoginAttempts, LastFailedLoginAt, LockoutEndsAt, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp + 1);

    /// <summary>
    /// Whether the password is older than <paramref name="maxAge"/>. Exposed as a hook
    /// for a future password-expiry policy; nothing enforces it today.
    /// </summary>
    public bool IsPasswordExpired(DateTimeOffset now, TimeSpan? maxAge) =>
        maxAge is { } age && PasswordChangedAt is { } changed && changed.Add(age) <= now;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return FailedLoginAttempts;
        yield return LastFailedLoginAt;
        yield return LockoutEndsAt;
        yield return PasswordChangedAt;
        yield return PhoneVerifiedAt;
        yield return EmailVerifiedAt;
        yield return RequiresPasswordChange;
        yield return SecurityStamp;
    }
}
