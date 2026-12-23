using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.Policies;
using Diaspora.Domain.Identity.Trust;
using Diaspora.Domain.Identity.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using Diaspora.SharedKernel.Results;
using Diaspora.SharedKernel.ValueObjects;

namespace Diaspora.Domain.Identity.Users;

/// <summary>
/// A Diaspora member. The aggregate root for identity, credentials and progressive access.
/// <para>
/// Every meaningful change goes through a method on this type; there are no public
/// setters. Expected failures come back as <see cref="Result"/> rather than exceptions,
/// matching the platform kernel's convention, so a handler can turn a refused transition
/// into a ProblemDetails response without a try/catch.
/// </para>
/// <para>
/// Sessions and devices are separate aggregates that reference this one. Loading a
/// member to authenticate a request must not drag in years of session history.
/// </para>
/// </summary>
public sealed class User : AggregateRoot<UserId>, IAuditableEntity, ISoftDeletable
{
    public const int MaxStatusReasonLength = 512;

    private readonly List<PasswordHistoryEntry> _passwordHistory = [];

    // ─── Profile ────────────────────────────────────────────────────────
    public FullName FullName { get; private set; } = default!;
    public PhoneNumber PhoneNumber { get; private set; } = default!;

    /// <summary>Optional at registration; Diaspora onboards on a phone number alone.</summary>
    public EmailAddress? Email { get; private set; }

    public CountryCode Nationality { get; private set; } = default!;
    public CountryCode CountryOfResidence { get; private set; } = default!;
    public LanguageCode PreferredLanguage { get; private set; } = default!;
    public TimeZoneIdentifier PreferredTimeZone { get; private set; } = default!;
    public AvatarReference? Avatar { get; private set; }

    // ─── Credentials & security ─────────────────────────────────────────
    public PasswordHash PasswordHash { get; private set; } = default!;
    public UserSecurityProfile Security { get; private set; } = default!;
    public IReadOnlyList<PasswordHistoryEntry> PasswordHistory => _passwordHistory.AsReadOnly();

    // ─── Authorisation & progressive access ─────────────────────────────
    public UserRole Role { get; private set; } = default!;
    public AccessState AccessState { get; private set; } = default!;

    /// <summary>
    /// The rung the member returns to when a suspension or hard lock is lifted: the one they were on
    /// when it landed, moved since by whatever Trust has decided about them.
    /// </summary>
    public AccessState? PreviousAccessState { get; private set; }

    public string? StatusReason { get; private set; }

    /// <summary>
    /// Why staff restricted the account, as a reason code's name (the platform's moderation reasons),
    /// beside the note in <see cref="StatusReason"/>. Set for a suspension or a closure by staff;
    /// null once the account is no longer restricted (7 Nov 2026).
    /// <para>
    /// A string rather than the code itself because the domain does not reference the contracts
    /// the list lives in; the application layer checks it is one.
    /// </para>
    /// </summary>
    public string? StatusReasonCode { get; private set; }

    public const int MaxStatusReasonCodeLength = 64;

    public DateTimeOffset? SuspendedUntil { get; private set; }

    /// <summary>
    /// When the member's own request to delete the account comes due, or null when none is waiting
    /// (21 Dec 2026). Until then the account is hidden and holds no session; signing in clears it.
    /// </summary>
    public DateTimeOffset? DeletionScheduledFor { get; private set; }

    /// <summary>Coarse status projected from <see cref="AccessState"/>; never stored separately.</summary>
    public AccountStatus AccountStatus => AccessState.ToAccountStatus();

    // ─── Activity ───────────────────────────────────────────────────────
    public DateTimeOffset? LastLoginAt { get; private set; }
    public DateTimeOffset? LastActiveAt { get; private set; }

    // ─── Auditing & soft delete ─────────────────────────────────────────
    public DateTimeOffset CreatedAt { get; private set; }
    public string? CreatedBy { get; private set; }
    public DateTimeOffset? ModifiedAt { get; private set; }
    public string? ModifiedBy { get; private set; }
    public DateTimeOffset? DeletedAt { get; private set; }
    public string? DeletedBy { get; private set; }
    public bool IsDeleted { get; private set; }

    private User() { }

    private User(
        UserId id,
        FullName fullName,
        PhoneNumber phoneNumber,
        PasswordHash passwordHash,
        CountryCode nationality,
        CountryCode countryOfResidence,
        LanguageCode preferredLanguage,
        TimeZoneIdentifier preferredTimeZone,
        DateTimeOffset now) : base(id)
    {
        FullName = fullName;
        PhoneNumber = phoneNumber;
        PasswordHash = passwordHash;
        Nationality = nationality;
        CountryOfResidence = countryOfResidence;
        PreferredLanguage = preferredLanguage;
        PreferredTimeZone = preferredTimeZone;
        Role = UserRole.CommunityUser;
        AccessState = AccessState.RegistrationStarted;
        Security = UserSecurityProfile.Initial(now);
        LastActiveAt = now;
    }

    /// <summary>
    /// Creates an account. The member lands on <see cref="AccessState.RegistrationStarted"/>
    /// and holds no usable access until the phone OTP is dispatched and confirmed.
    /// </summary>
    public static User Register(
        FullName fullName,
        PhoneNumber phoneNumber,
        PasswordHash passwordHash,
        CountryCode nationality,
        CountryCode countryOfResidence,
        LanguageCode preferredLanguage,
        TimeZoneIdentifier preferredTimeZone,
        DateTimeOffset now,
        string? referralCode = null,
        bool? allowsMarketing = null)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        ArgumentNullException.ThrowIfNull(phoneNumber);
        ArgumentNullException.ThrowIfNull(passwordHash);
        ArgumentNullException.ThrowIfNull(nationality);
        ArgumentNullException.ThrowIfNull(countryOfResidence);
        ArgumentNullException.ThrowIfNull(preferredLanguage);
        ArgumentNullException.ThrowIfNull(preferredTimeZone);

        var user = new User(
            UserId.New(), fullName, phoneNumber, passwordHash,
            nationality, countryOfResidence, preferredLanguage, preferredTimeZone, now);

        user.RaiseDomainEvent(new UserRegisteredDomainEvent(
            user.Id,
            phoneNumber.Value,
            fullName.Value,
            nationality.Value,
            countryOfResidence.Value,
            preferredLanguage.Value,
            string.IsNullOrWhiteSpace(referralCode) ? null : referralCode.Trim(),
            allowsMarketing));

        return user;
    }

    // ─── Phone verification ─────────────────────────────────────────────

    /// <summary>
    /// Moves the member to <see cref="AccessState.PhoneVerificationPending"/> once the
    /// first OTP has actually been dispatched. Kept separate from registration so a
    /// failed SMS send leaves the account visibly incomplete rather than stranded in a
    /// state that claims a code is waiting.
    /// </summary>
    public Result BeginPhoneVerification(DateTimeOffset now) =>
        TransitionTo(AccessState.PhoneVerificationPending, AccessStateChangeReason.Registration, now);

    /// <summary>
    /// Confirms the phone number and promotes the member to limited access — the point
    /// at which Diaspora becomes browsable.
    /// </summary>
    public Result ConfirmPhoneVerified(DateTimeOffset now)
    {
        if (Security.PhoneVerifiedAt is not null)
        {
            return Result.Failure(UserErrors.PhoneAlreadyVerified);
        }

        var transition = TransitionTo(
            AccessState.LimitedAccess, AccessStateChangeReason.PhoneVerified, now);
        if (transition.IsFailure)
        {
            return transition;
        }

        Security = Security.WithPhoneVerified(now);
        RaiseDomainEvent(new UserPhoneVerifiedDomainEvent(Id, PhoneNumber.Value, now));

        return Result.Success();
    }

    public bool IsPhoneVerified => Security.PhoneVerifiedAt is not null;

    public bool IsEmailVerified => Email is not null && Security.EmailVerifiedAt is not null;

    /// <summary>
    /// Records that the member opened a verification link sent to <paramref name="address"/>.
    /// <para>
    /// Refused when the address on the account is no longer the one the link was sent to: a link
    /// proves ownership of one address, and the member may have changed it since. Succeeds without
    /// change when already verified, because a member who taps the same link twice has done
    /// nothing wrong.
    /// </para>
    /// </summary>
    public Result ConfirmEmailVerified(EmailAddress address, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(address);

        if (Email is null || Email != address)
        {
            return Result.Failure(UserErrors.EmailVerificationAddressChanged);
        }

        if (IsEmailVerified) return Result.Success();

        Security = Security.WithEmailVerified(now);
        RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, ["EmailVerified"], now));

        // The fact as itself, for Trust's checklist. Raised only on the first confirmation; an
        // account verified before this existed is re-announced by an operator instead.
        RaiseDomainEvent(new UserEmailVerifiedDomainEvent(Id, Email.Value, now));

        return Result.Success();
    }

    // ─── Authentication ─────────────────────────────────────────────────

    /// <summary>
    /// Whether the account may hold a session at all: not closed, not hard-locked, not disabled,
    /// and on a rung that allows authentication. Asked at sign-in once the password is proved, on
    /// every request a token makes, and on every refresh.
    /// <para>
    /// <b>A failed-login lockout is deliberately not part of this</b> (7 Dec 2026). It used to be,
    /// and because this runs on every request it signed members out: five wrong passwords from
    /// anybody who knew their address failed every token they held, and their next refresh revoked
    /// the session for good. A lockout pauses new sign-ins only, and sign-in asks
    /// <see cref="UserSecurityProfile.IsLockedOut"/> itself, before it looks at the password. That
    /// was also the only check here that depended on the time, so the method no longer takes one.
    /// </para>
    /// <para>
    /// <b>A deletion waiting to come due is checked last</b> (21 Dec 2026). Sign-in cancels the
    /// deletion when that is the only refusal, so an account that is also closed or locked must be
    /// refused for that reason first rather than reopened by the password.
    /// </para>
    /// </summary>
    public Result EnsureCanAuthenticate()
    {
        if (IsDeleted)
        {
            return Result.Failure(UserErrors.AccountDisabled);
        }

        if (AccessState == AccessState.Locked)
        {
            return Result.Failure(UserErrors.AccountLocked);
        }

        if (AccessState == AccessState.Disabled)
        {
            return Result.Failure(UserErrors.AccountDisabled);
        }

        if (!AccessState.AllowsAuthentication)
        {
            return Result.Failure(UserErrors.AuthenticationNotAllowed);
        }

        if (IsDeletionScheduled)
        {
            return Result.Failure(UserErrors.AccountDeletionScheduled);
        }

        return Result.Success();
    }

    /// <summary>
    /// Records a wrong password, starting the temporary lockout once the policy's attempt budget
    /// is spent. The access state is untouched: a forgotten password must not push anyone off the
    /// progressive access ladder.
    /// <para>
    /// During a lockout it records and raises nothing: nothing tried then changes the lockout (see
    /// <see cref="UserSecurityProfile.RecordFailedLogin"/>), so there is nothing to announce. The
    /// event's <c>LockedOut</c> is therefore true exactly once per lockout, on the wrong password
    /// that started it, which is what lets the member be told once rather than on every guess.
    /// </para>
    /// </summary>
    public void RecordFailedLogin(DateTimeOffset now, LockoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        if (Security.IsLockedOut(now))
        {
            return;
        }

        Security = Security.RecordFailedLogin(now, policy);

        var lockedOut = Security.IsLockedOut(now);

        RaiseDomainEvent(new UserLoginFailedDomainEvent(
            Id, Security.FailedLoginAttempts, lockedOut, now, lockedOut ? Security.LockoutEndsAt : null));
    }

    public void RecordSuccessfulLogin(SessionId sessionId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sessionId);

        Security = Security.ClearFailedLogins();
        LastLoginAt = now;
        LastActiveAt = now;

        RaiseDomainEvent(new UserLoggedInDomainEvent(Id, sessionId, AccessState.Name, now));
    }

    public void RecordActivity(DateTimeOffset now) => LastActiveAt = now;

    // ─── Password management ────────────────────────────────────────────

    /// <summary>
    /// Tests a candidate password against retired hashes. The predicate is supplied by
    /// the caller because only the infrastructure hasher knows how to compare them —
    /// the domain holds the history without being able to read it.
    /// </summary>
    public bool MatchesHistoricalPassword(Func<PasswordHash, bool> matcher)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        return _passwordHistory.Any(entry => matcher(entry.Hash));
    }

    public bool MatchesCurrentPassword(Func<PasswordHash, bool> matcher)
    {
        ArgumentNullException.ThrowIfNull(matcher);
        return matcher(PasswordHash);
    }

    /// <summary>
    /// Replaces the password. Rotates the security stamp, which invalidates every access
    /// token already in the wild — callers are expected to revoke sessions too.
    /// </summary>
    public Result ChangePassword(
        PasswordHash newHash,
        DateTimeOffset now,
        PasswordHistoryPolicy historyPolicy,
        bool wasReset = false)
    {
        ArgumentNullException.ThrowIfNull(newHash);
        ArgumentNullException.ThrowIfNull(historyPolicy);

        if (PasswordHash == newHash)
        {
            return Result.Failure(UserErrors.SamePassword);
        }

        _passwordHistory.Add(PasswordHistoryEntry.Create(Id, PasswordHash, now));
        TrimPasswordHistory(historyPolicy);

        PasswordHash = newHash;
        Security = Security.WithPasswordChanged(now);

        RaiseDomainEvent(new UserPasswordChangedDomainEvent(Id, wasReset, now));

        return Result.Success();
    }

    /// <summary>
    /// Re-stores the same password under stronger hashing parameters.
    /// <para>
    /// Not a password change: no history entry, no security stamp rotation, no event. The
    /// member's credential is unchanged — only its representation improved — so nothing
    /// they hold should stop working.
    /// </para>
    /// </summary>
    public void UpgradePasswordHash(PasswordHash rehashed)
    {
        ArgumentNullException.ThrowIfNull(rehashed);
        PasswordHash = rehashed;
    }

    /// <summary>
    /// Forces a password change on next sign-in. A hook for a future expiry policy;
    /// nothing in B2 calls it automatically.
    /// </summary>
    public void RequirePasswordChange() => Security = Security.WithPasswordChangeRequired();

    public bool IsPasswordExpired(DateTimeOffset now, TimeSpan? maxAge) =>
        Security.IsPasswordExpired(now, maxAge);

    private void TrimPasswordHistory(PasswordHistoryPolicy policy)
    {
        if (policy.Depth <= 0)
        {
            _passwordHistory.Clear();
            return;
        }

        var excess = _passwordHistory.Count - policy.Depth;
        if (excess <= 0) return;

        var stale = _passwordHistory
            .OrderBy(entry => entry.RetiredAt)
            .Take(excess)
            .ToList();

        foreach (var entry in stale)
        {
            _passwordHistory.Remove(entry);
        }
    }

    // ─── Profile ────────────────────────────────────────────────────────

    public Result UpdateProfile(
        FullName fullName,
        CountryCode nationality,
        CountryCode countryOfResidence,
        LanguageCode preferredLanguage,
        TimeZoneIdentifier preferredTimeZone,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(fullName);
        ArgumentNullException.ThrowIfNull(nationality);
        ArgumentNullException.ThrowIfNull(countryOfResidence);
        ArgumentNullException.ThrowIfNull(preferredLanguage);
        ArgumentNullException.ThrowIfNull(preferredTimeZone);

        var changed = new List<string>();

        if (FullName != fullName) { FullName = fullName; changed.Add(nameof(FullName)); }
        if (Nationality != nationality) { Nationality = nationality; changed.Add(nameof(Nationality)); }
        if (CountryOfResidence != countryOfResidence)
        {
            CountryOfResidence = countryOfResidence;
            changed.Add(nameof(CountryOfResidence));
        }
        if (PreferredLanguage != preferredLanguage)
        {
            PreferredLanguage = preferredLanguage;
            changed.Add(nameof(PreferredLanguage));
        }
        if (PreferredTimeZone != preferredTimeZone)
        {
            PreferredTimeZone = preferredTimeZone;
            changed.Add(nameof(PreferredTimeZone));
        }

        if (changed.Count > 0)
        {
            RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, changed, now));
        }

        return Result.Success();
    }

    /// <summary>
    /// Replaces the sign-in address with one the member has just proved they receive mail at.
    /// <para>
    /// Only the email-change confirmation calls this, after the signed link sent to
    /// <paramref name="newEmail"/> was opened, so the new address arrives already verified: the
    /// link is the proof. It is announced as a verification as well as a profile change, so
    /// Trust's mirror and every other consumer of <see cref="UserEmailVerifiedDomainEvent"/> hear
    /// about the address that is now on the account.
    /// </para>
    /// </summary>
    public Result ChangeEmail(EmailAddress newEmail, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(newEmail);

        if (Email == newEmail)
        {
            return Result.Failure(UserErrors.EmailChangeSameAddress);
        }

        Email = newEmail;
        Security = Security.WithEmailVerified(now);

        RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, [nameof(Email), "EmailVerified"], now));
        RaiseDomainEvent(new UserEmailVerifiedDomainEvent(Id, newEmail.Value, now));

        return Result.Success();
    }

    /// <summary>
    /// Replaces the phone number with one the member has just proved they hold (20 Dec 2026).
    /// <para>
    /// Only the phone-change confirmation calls this, after the code sent to
    /// <paramref name="newNumber"/> was entered, so the new number arrives already verified: the
    /// code is the proof. It is announced as a verification as well as a profile change, so the
    /// audit trail and Trust's mirror hear about the number that is now on the account, as they do
    /// for the one confirmed at registration. The access ladder is not touched; the member is
    /// already past the phone rung, and the security stamp is kept so the session that confirmed
    /// stays signed in.
    /// </para>
    /// </summary>
    public Result ChangePhoneNumber(PhoneNumber newNumber, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(newNumber);

        if (PhoneNumber == newNumber)
        {
            return Result.Failure(UserErrors.PhoneChangeSameNumber);
        }

        PhoneNumber = newNumber;
        Security = Security.WithPhoneChanged(now);

        RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, [nameof(PhoneNumber), "PhoneVerified"], now));
        RaiseDomainEvent(new UserPhoneVerifiedDomainEvent(Id, newNumber.Value, now));

        return Result.Success();
    }

    public Result SetEmail(EmailAddress? email, DateTimeOffset now)
    {
        if (Email == email) return Result.Success();

        Email = email;

        // A proof of ownership belongs to the address that received the link. Without this, the
        // first address's verification would carry over to whatever replaced it (found 5 Oct 2026,
        // when verification was first wired: nothing had ever set the timestamp, so nothing had
        // ever needed clearing).
        Security = Security.WithEmailUnverified();
        RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, [nameof(Email)], now));

        return Result.Success();
    }

    public Result SetAvatar(AvatarReference? avatar, DateTimeOffset now)
    {
        if (Avatar == avatar) return Result.Success();

        Avatar = avatar;
        RaiseDomainEvent(new UserProfileUpdatedDomainEvent(Id, [nameof(Avatar)], now));
        RaiseDomainEvent(new UserAvatarChangedDomainEvent(Id, avatar?.StorageKey, now));

        return Result.Success();
    }

    /// <summary>
    /// Gives the member a platform role, and says so.
    /// <para>
    /// The member is told (7 Nov 2026): a role changed with nobody told was how staff accounts were
    /// made and unmade until then. Giving the role a member already holds changes nothing and says
    /// nothing.
    /// </para>
    /// </summary>
    public void AssignRole(UserRole role, string? reason = null, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(role);

        if (Role == role)
        {
            return;
        }

        var previous = Role;
        Role = role;

        RaiseDomainEvent(new UserRoleChangedDomainEvent(
            Id,
            previous.Name,
            role.Name,
            string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            now ?? DateTimeOffset.UtcNow));
    }

    // ─── Verification (Trust Engine boundary) ───────────────────────────

    /// <summary>
    /// Records that the member has asked to be verified. This is the only verification
    /// decision Identity is entitled to make — that a request exists. The verdict is the
    /// Trust Engine's, delivered back through <see cref="ApplyTrustDecision"/>.
    /// </summary>
    public Result RequestVerification(DateTimeOffset now)
    {
        if (AccessState.IsAwaitingTrustDecision)
        {
            return Result.Failure(UserErrors.VerificationAlreadyRequested);
        }

        if (AccessState != AccessState.LimitedAccess)
        {
            return Result.Failure(UserErrors.NotEligibleForVerification);
        }

        var transition = TransitionTo(
            AccessState.VerificationPending, AccessStateChangeReason.VerificationRequested, now);
        if (transition.IsFailure)
        {
            return transition;
        }

        RaiseDomainEvent(new UserVerificationRequestedDomainEvent(
            Id, CountryOfResidence.Value, Nationality.Value, now));

        return Result.Success();
    }

    /// <summary>
    /// Applies a verdict from the Trust &amp; Verification Engine. Identity translates the
    /// outcome into a position on the access ladder and nothing more — it does not know
    /// or store why the decision went the way it did beyond the supplied reason string.
    /// <para>
    /// <b>A verdict never ends a restriction</b> (23 Dec 2026). It says who the member is, and nothing about
    /// why staff stopped them. While the account is suspended or locked, it moves the rung the member will
    /// return to and announces nothing, because what they are told about their account is still the
    /// restriction. A closed account takes no verdict: it reopens at limited access whatever was proven before.
    /// </para>
    /// </summary>
    public Result ApplyTrustDecision(TrustDecision decision, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(decision);

        if (AccessState == AccessState.Disabled)
        {
            return Result.Failure(UserErrors.AccountDisabled);
        }

        var rung = AccessState.IsRestricted ? PreviousAccessState ?? AccessState.LimitedAccess : AccessState;

        // The phone number comes first: without one confirmed there is no rung for a verdict to move.
        if (!rung.IsOnboarded)
        {
            return Result.Failure(UserErrors.NotEligibleForVerification);
        }

        var steps = decision.StepsFrom(rung);
        if (steps.Count == 0)
        {
            return Result.Success();
        }

        if (!AccessState.IsRestricted)
        {
            return TransitionThrough(steps, decision.ChangeReason, now, decision.Reason);
        }

        if (!AccessStateTransitions.AreAllowed(rung, steps))
        {
            return Result.Failure(UserErrors.InvalidStateTransition(rung, steps[^1]));
        }

        PreviousAccessState = steps[^1];

        return Result.Success();
    }

    // ─── Account lifecycle ──────────────────────────────────────────────

    /// <summary>
    /// Suspends the account, with the note staff wrote and, when they gave one, the reason code and
    /// the date it ends.
    /// </summary>
    public Result Suspend(string reason, DateTimeOffset? until, DateTimeOffset now, string? reasonCode = null)
    {
        // Set before the move, so the state-change event can tell the member when it ends
        // (7 Nov 2026: the notice said "Suspended" and nothing about how long).
        var previousUntil = SuspendedUntil;
        SuspendedUntil = until;

        var transition = TransitionTo(
            AccessState.Suspended, AccessStateChangeReason.ModerationSuspension, now, reason, reasonCode);
        if (transition.IsFailure)
        {
            SuspendedUntil = previousUntil;
            return transition;
        }
        RaiseDomainEvent(new UserAccountSuspendedDomainEvent(Id, StatusReason ?? string.Empty, until, now));

        return Result.Success();
    }

    /// <summary>
    /// Lifts a suspension or a hard lock, returning the member to the rung in
    /// <see cref="PreviousAccessState"/>.
    /// <para>
    /// <paramref name="note"/> is what the member is told about the lifting. Until 7 Nov 2026 the
    /// notice for a reinstatement repeated the suspension's own reason, because the reason was still
    /// on the account when the move was announced.
    /// </para>
    /// </summary>
    public Result Reinstate(DateTimeOffset now, AccessStateChangeReason reason, string? note = null)
    {
        if (AccessState != AccessState.Suspended && AccessState != AccessState.Locked)
        {
            return Result.Failure(UserErrors.InvalidStateTransition(AccessState, AccessState.LimitedAccess));
        }

        var target = PreviousAccessState ?? AccessState.LimitedAccess;
        if (!AccessState.CanTransitionTo(target))
        {
            target = AccessState.LimitedAccess;
        }

        var restrictionReason = StatusReason;
        StatusReason = null;

        var transition = TransitionTo(target, reason, now, note);
        if (transition.IsFailure)
        {
            StatusReason = restrictionReason;
            return transition;
        }

        SuspendedUntil = null;
        StatusReason = null;
        Security = Security.ClearFailedLogins();

        RaiseDomainEvent(new UserAccountReinstatedDomainEvent(Id, target.Name, now));

        return Result.Success();
    }

    /// <summary>
    /// Applies a security hard lock. Distinct from the failed-login lockout: this one
    /// does not expire on a timer and requires account recovery to clear.
    /// </summary>
    public Result Lock(string reason, DateTimeOffset now)
    {
        var transition = TransitionTo(AccessState.Locked, AccessStateChangeReason.SecurityLock, now, reason);
        if (transition.IsFailure)
        {
            return transition;
        }

        Security = Security.WithRotatedSecurityStamp();
        RaiseDomainEvent(new UserAccountLockedDomainEvent(Id, StatusReason ?? string.Empty, now));

        return Result.Success();
    }

    public Result Disable(string reason, DateTimeOffset now, string? reasonCode = null) =>
        Close(reason, AccessStateChangeReason.AccountDisabled, now, reasonCode);

    /// <summary>
    /// Moves the account to <see cref="AccessState.Disabled"/> for a closure by staff or for an erasure,
    /// which share everything but the reason the move is announced with: the closure notice tells a
    /// member how to appeal, and nobody is left to read it after an erasure.
    /// </summary>
    private Result Close(string note, AccessStateChangeReason why, DateTimeOffset now, string? reasonCode = null)
    {
        var transition = TransitionTo(AccessState.Disabled, why, now, note, reasonCode);
        if (transition.IsFailure)
        {
            return transition;
        }

        Security = Security.WithRotatedSecurityStamp();
        RaiseDomainEvent(new UserAccountDisabledDomainEvent(Id, StatusReason ?? string.Empty, now));

        return Result.Success();
    }

    /// <summary>
    /// Reopens a disabled account. Re-entry is always at limited access — trust has to
    /// be earned again through the Trust Engine.
    /// <para>
    /// Nothing called this until 7 Nov 2026: a closed member's appeal had no way to be honoured. An
    /// erased account is never reopened (see <see cref="Anonymize"/>).
    /// </para>
    /// </summary>
    public Result Reactivate(DateTimeOffset now, string? note = null)
    {
        if (IsAnonymized)
        {
            return Result.Failure(UserErrors.InvalidStateTransition(AccessState, AccessState.LimitedAccess));
        }

        var closureReason = StatusReason;
        StatusReason = null;

        var transition = TransitionTo(
            AccessState.LimitedAccess, AccessStateChangeReason.AccountReactivated, now, note);
        if (transition.IsFailure)
        {
            StatusReason = closureReason;
            return transition;
        }

        StatusReason = null;
        SuspendedUntil = null;

        RaiseDomainEvent(new UserAccountReinstatedDomainEvent(Id, AccessState.Name, now));

        return Result.Success();
    }

    // ─── State machine ──────────────────────────────────────────────────

    private Result TransitionTo(
        AccessState target,
        AccessStateChangeReason reason,
        DateTimeOffset now,
        string? notes = null,
        string? reasonCode = null) =>
        TransitionThrough([target], reason, now, notes, reasonCode);

    /// <summary>
    /// The single choke point for access state changes. Every transition is validated
    /// against <see cref="AccessStateTransitions"/> and announced with the same event,
    /// so no caller can move an account sideways without the platform noticing.
    /// <para>
    /// Several steps taken at once are one move. The member hears once, about where they were and where they
    /// are now, and not about each rung on the way.
    /// </para>
    /// </summary>
    private Result TransitionThrough(
        IReadOnlyList<AccessState> steps,
        AccessStateChangeReason reason,
        DateTimeOffset now,
        string? notes = null,
        string? reasonCode = null)
    {
        var from = AccessState;
        var target = steps[^1];

        if (!AccessStateTransitions.AreAllowed(from, steps))
        {
            return Result.Failure(UserErrors.InvalidStateTransition(from, target));
        }

        if (from.IsRestricted && !target.IsRestricted && !AccessStateTransitions.LiftsRestriction(reason))
        {
            return Result.Failure(
                from == AccessState.Disabled ? UserErrors.AccountDisabled
                : from == AccessState.Locked ? UserErrors.AccountLocked
                : UserErrors.InvalidStateTransition(from, target));
        }

        // Only remember the rung we can meaningfully return to. Chaining Suspended into
        // Locked must not overwrite the original position with "Suspended".
        if (target.IsRestricted && !from.IsRestricted)
        {
            PreviousAccessState = from;
        }
        else if (!target.IsRestricted)
        {
            PreviousAccessState = null;
        }

        AccessState = target;

        if (!string.IsNullOrWhiteSpace(notes))
        {
            var trimmed = notes.Trim();
            StatusReason = trimmed.Length <= MaxStatusReasonLength
                ? trimmed
                : trimmed[..MaxStatusReasonLength];
        }

        // A reason code describes a restriction staff placed, and only the move that places it
        // supplies one: a lock, or any move back off the restricted rungs, leaves none behind.
        StatusReasonCode = target.IsRestricted && !string.IsNullOrWhiteSpace(reasonCode)
            ? reasonCode.Trim()
            : null;

        RaiseDomainEvent(new UserAccessStateChangedDomainEvent(
            Id, from.Name, target.Name, reason, StatusReason, now)
        {
            Until = target.Name == AccessState.Suspended.Name ? SuspendedUntil : null,
            ReasonCode = StatusReasonCode
        });

        return Result.Success();
    }

    // ─── Deletion at the member's request ───────────────────────────────

    /// <summary>Whether the member has asked for the account to be deleted and the wait is running.</summary>
    public bool IsDeletionScheduled => DeletionScheduledFor is not null;

    /// <summary>Whether the wait has ended, so the account may be erased.</summary>
    public bool IsDeletionDue(DateTimeOffset now) => DeletionScheduledFor is { } due && due <= now;

    /// <summary>
    /// Starts the wait before the account is erased (owner's decision, 21 Dec 2026: thirty days).
    /// <para>
    /// <b>The account disappears now, not at the end.</b> The security stamp is rotated, so every token
    /// already issued stops working, and <see cref="EnsureCanAuthenticate"/> refuses the account until
    /// the member signs in, which cancels the deletion. The caller ends the sessions.
    /// </para>
    /// <para>
    /// Asking again keeps the first date: it is the same request, and a date that moved later with
    /// each tap would put off the erasure the member asked for.
    /// </para>
    /// </summary>
    public Result ScheduleDeletion(DateTimeOffset now, TimeSpan wait)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(wait, TimeSpan.Zero);

        if (IsDeleted)
        {
            return Result.Failure(UserErrors.AccountDisabled);
        }

        DeletionScheduledFor ??= now.Add(wait);
        Security = Security.WithRotatedSecurityStamp();

        return Result.Success();
    }

    /// <summary>
    /// Stops a deletion the member asked for, because they signed in during the wait. Nothing waiting
    /// is not an error; an account already erased cannot be brought back this way.
    /// </summary>
    public Result CancelDeletion()
    {
        if (IsDeleted)
        {
            return Result.Failure(UserErrors.AccountDisabled);
        }

        DeletionScheduledFor = null;

        return Result.Success();
    }

    /// <summary>
    /// Moves the erasure back to <paramref name="until"/>: the wait ended while something still had to
    /// be settled first. The account stays hidden meanwhile, and the deletion is never dropped quietly.
    /// </summary>
    public Result PostponeDeletion(DateTimeOffset until)
    {
        if (IsDeleted || DeletionScheduledFor is null)
        {
            return Result.Failure(UserErrors.AccountDeletionNotScheduled);
        }

        DeletionScheduledFor = until;

        return Result.Success();
    }

    // ─── Erasure ────────────────────────────────────────────────────────

    /// <summary>
    /// Replaces every field that names a person, and closes the account for good.
    /// <para>
    /// <b>Anonymisation rather than deletion, and the reason is the schema.</b> Two hundred and
    /// sixteen foreign keys across this platform point at a member: a listing has a seller, a message
    /// has an author, a ledger entry has an actor. Deleting the row would either break all of them or
    /// cascade into destroying content other members are still reading. What a member is entitled to
    /// is that the platform stops holding a person; they are not entitled to delete a conversation
    /// somebody else took part in.
    /// </para>
    /// <para>
    /// So the row survives, the references stay valid, and everything that identified a human being is
    /// gone: name, phone number, email, avatar. The security stamp is rotated, which invalidates every
    /// access token already issued, and the account is closed and soft-deleted so nothing can sign in
    /// again or reactivate it.
    /// </para>
    /// <para>
    /// <paramref name="anonymizedPhoneNumber"/> is supplied rather than derived here because it has to
    /// be <em>unique</em> — <c>ix_users_phone_number</c> is unconditionally unique and does not exclude
    /// deleted rows, so two erased members cannot share a placeholder. The caller draws it from a
    /// sequence; the aggregate is not the place to reach for one.
    /// </para>
    /// <para>
    /// <b>Irreversible by construction.</b> <see cref="Restore"/> would clear the soft-delete flag and
    /// give back an account whose profile is tombstones — so erasure closes the account first, and
    /// <see cref="Reactivate"/> from <see cref="AccessState.Disabled"/> would return a member to
    /// limited access with no name and a phone number nobody can dial. Nothing calls either on an
    /// erased account, and <see cref="IsAnonymized"/> exists so a caller can refuse to.
    /// </para>
    /// </summary>
    public Result Anonymize(
        PhoneNumber anonymizedPhoneNumber, FullName tombstoneName, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(anonymizedPhoneNumber);
        ArgumentNullException.ThrowIfNull(tombstoneName);

        if (IsAnonymized)
        {
            // Erasing twice is not an error. A member whose request was interrupted and retried should
            // get the same answer as one whose request completed, and a second pass must not raise a
            // second event or rotate a stamp that already invalidated everything.
            return Result.Success();
        }

        if (AccessState != AccessState.Disabled)
        {
            var closed = Close(ErasedStatusReason, AccessStateChangeReason.AccountErased, now);
            if (closed.IsFailure)
            {
                return closed;
            }
        }

        DeletionScheduledFor = null;
        FullName = tombstoneName;
        PhoneNumber = anonymizedPhoneNumber;
        Email = null;
        Avatar = null;
        LastLoginAt = null;
        LastActiveAt = null;
        StatusReason = ErasedStatusReason;

        // The history is a list of hashes of passwords this person chose, and a password is reused
        // across services often enough that keeping the hashes of somebody who has left is a liability
        // with no purpose.
        _passwordHistory.Clear();

        Security = Security.WithRotatedSecurityStamp();

        MarkDeleted(now, Id.Value.ToString());

        RaiseDomainEvent(new UserAnonymizedDomainEvent(Id, now));

        return Result.Success();
    }

    /// <summary>The status reason an erased account carries, and the marker that it is one.</summary>
    public const string ErasedStatusReason = "Erased at the member's request.";

    /// <summary>
    /// Whether this account has been erased. Read before offering anything that assumes a person is
    /// behind it — reactivation above all.
    /// </summary>
    public bool IsAnonymized =>
        IsDeleted &&
        AccessState == AccessState.Disabled &&
        string.Equals(StatusReason, ErasedStatusReason, StringComparison.Ordinal);

    // ─── Auditing & soft delete ─────────────────────────────────────────

    public void SetCreated(DateTimeOffset timestamp, string? userId)
    {
        CreatedAt = timestamp;
        CreatedBy = userId;
    }

    public void SetModified(DateTimeOffset timestamp, string? userId)
    {
        ModifiedAt = timestamp;
        ModifiedBy = userId;
    }

    public void MarkDeleted(DateTimeOffset timestamp, string? userId)
    {
        IsDeleted = true;
        DeletedAt = timestamp;
        DeletedBy = userId;
        Security = Security.WithRotatedSecurityStamp();
    }

    public void Restore()
    {
        IsDeleted = false;
        DeletedAt = null;
        DeletedBy = null;
    }
}
