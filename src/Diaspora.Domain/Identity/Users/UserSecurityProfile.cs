using Diaspora.Domain.Identity.Policies;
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
    /// Records a wrong password. The policy's <see cref="LockoutPolicy.MaxFailedAttempts"/>-th in a
    /// row pauses signing in, and so does every one after it, each for longer (see
    /// <see cref="LockoutPolicy"/>); the access state is untouched.
    /// <para>
    /// <b>Nothing tried during a pause changes it</b> (7 Dec 2026). Each wrong password used to
    /// restart the fifteen minutes, so a member trying to remember their password kept pushing the
    /// end back without being told. Sign-in no longer checks a password during a pause, so this is
    /// reached then only by mistake, and it changes nothing when it is.
    /// </para>
    /// <para>
    /// <b>The count carries on past a pause</b> (8 Dec 2026), which is what makes the next pause
    /// longer, as a phone's does. It is forgotten after the policy's
    /// <see cref="LockoutPolicy.ForgetFailuresAfter"/> without a wrong password, so four slips a
    /// month ago do not count towards today; a successful sign-in or a password reset forgets it at
    /// once.
    /// </para>
    /// </summary>
    public UserSecurityProfile RecordFailedLogin(DateTimeOffset now, LockoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (IsLockedOut(now))
        {
            return this;
        }

        var attempts = CountedFailures(now, policy) + 1;
        DateTimeOffset? pausedUntil = attempts >= policy.MaxFailedAttempts
            ? now.Add(policy.PauseAfter(attempts))
            : null;

        return new UserSecurityProfile(
            attempts, now, pausedUntil, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);
    }

    /// <summary>
    /// How many more wrong passwords may be tried before signing in pauses. None during a pause —
    /// and none after one either, until the run is forgotten: then the next wrong password pauses it
    /// again, for longer.
    /// </summary>
    public int AttemptsRemaining(DateTimeOffset now, LockoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        return IsLockedOut(now)
            ? 0
            : Math.Max(0, policy.MaxFailedAttempts - CountedFailures(now, policy));
    }

    /// <summary>How long is left of the current pause; zero when signing in is not paused.</summary>
    public TimeSpan PauseRemaining(DateTimeOffset now) =>
        LockoutEndsAt is { } ends && ends > now ? ends - now : TimeSpan.Zero;

    /// <summary>The wrong passwords that still count: none once the run has been forgotten.</summary>
    private int CountedFailures(DateTimeOffset now, LockoutPolicy policy) =>
        LastFailedLoginAt is { } last && now - last < policy.ForgetFailuresAfter
            ? FailedLoginAttempts
            : 0;

    public UserSecurityProfile ClearFailedLogins() =>
        new(0, LastFailedLoginAt, null, PasswordChangedAt,
            PhoneVerifiedAt, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);

    public UserSecurityProfile WithPasswordChanged(DateTimeOffset now) =>
        new(0, LastFailedLoginAt, null, now,
            PhoneVerifiedAt, EmailVerifiedAt, false, SecurityStamp + 1);

    public UserSecurityProfile WithPhoneVerified(DateTimeOffset now) =>
        new(0, LastFailedLoginAt, null, PasswordChangedAt,
            now, EmailVerifiedAt, RequiresPasswordChange, SecurityStamp);

    /// <summary>
    /// Records that a new number was proved, and nothing else. Unlike <see cref="WithPhoneVerified"/>,
    /// which ends registration and so starts the sign-in counters afresh, this is reached by a member
    /// already signed in: a run of wrong passwords, or a pause on new sign-ins, belongs to sign-in and
    /// must outlast a change of phone.
    /// </summary>
    public UserSecurityProfile WithPhoneChanged(DateTimeOffset now) =>
        new(FailedLoginAttempts, LastFailedLoginAt, LockoutEndsAt, PasswordChangedAt,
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
