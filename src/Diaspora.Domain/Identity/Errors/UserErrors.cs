using System.Globalization;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Domain.Identity.Errors;

/// <summary>
/// Typed failures the <c>User</c> aggregate can return.
/// <para>
/// Authentication failures are deliberately coarse: <see cref="WrongSignInDetails"/> answers an
/// unknown address and a wrong password alike, with the same count of tries left, and
/// <see cref="SignInPaused"/> answers any password during a pause, so the API cannot be used to
/// enumerate which addresses are registered or to learn that a guess was right.
/// </para>
/// </summary>
public static class UserErrors
{
    public static readonly Error NotFound =
        Error.NotFound("Identity.User.NotFound", "The requested account could not be found.");

    public static readonly Error PhoneAlreadyRegistered =
        Error.Conflict("Identity.User.PhoneAlreadyRegistered", "An account already exists for this phone number.");

    public static readonly Error EmailAlreadyRegistered =
        Error.Conflict("Identity.User.EmailAlreadyRegistered", "An account already exists for this email address.");

    /// <summary>
    /// Nobody may open an account with this address or this number for now: whoever had it deleted their account while
    /// they were suspended (owner's decision 6, 23 Dec 2026).
    /// <para>
    /// <b>Not "already registered", which would be untrue</b> and would send them to sign in to an account that is gone.
    /// It does not say which of the two it is, nor why: somebody else may have been given the number since, and has a
    /// right to an answer that accuses them of nothing. Support can look into it.
    /// </para>
    /// <para>
    /// Forbidden and not a conflict, because the app adds "Try signing in instead" to a conflict at sign-up.
    /// </para>
    /// </summary>
    public static readonly Error ContactDetailsNotAccepted =
        Error.Forbidden(
            "Identity.User.ContactDetailsNotAccepted",
            "We can't open an account with these details. Contact support if you think this is a mistake.");

    /// <summary>
    /// The same, for a member who puts such an address on the account they have. Told only once they have shown that the
    /// address or the number is theirs, wherever that is asked of them. A validation failure, because that is the kind
    /// whose words the app shows as they are.
    /// </summary>
    public static readonly Error EmailNotAccepted =
        Error.Validation(
            "Identity.User.EmailNotAccepted",
            "We can't use this email address. Contact support if you think this is a mistake.");

    /// <inheritdoc cref="EmailNotAccepted"/>
    public static readonly Error PhoneNotAccepted =
        Error.Validation(
            "Identity.User.PhoneNotAccepted",
            "We can't use this phone number. Contact support if you think this is a mistake.");

    /// <summary>
    /// One coarse refusal for every credential exchange.
    /// <para>
    /// <b>It names no field, and that is deliberate twice over.</b> It has to stay coarse so
    /// sign-in cannot be used to enumerate accounts — "no such address" and "wrong password" are
    /// answered identically, in timing and in words. And it is shared by password sign-in, phone OTP
    /// sign-in and device registration, so naming any one channel is wrong in the others.
    /// </para>
    /// <para>
    /// It used to read "The phone number or password is incorrect", written when sign-in was
    /// phone-based. After the move to email and password it told members to check a phone number the
    /// form does not ask for.
    /// </para>
    /// </summary>
    public static readonly Error InvalidCredentials =
        Error.Unauthorized("Identity.User.InvalidCredentials", "Those sign-in details are not right.");

    /// <summary>
    /// The detail on <see cref="WrongSignInDetails"/> that says how many tries are left. The app reads
    /// it into "You have 4 attempts left."
    /// </summary>
    public const string AttemptsRemainingDetail = "attemptsRemaining";

    /// <summary>
    /// A wrong password, or an address with no account — told apart by nothing (8 Dec 2026).
    /// <para>
    /// <b>It says how many tries are left before signing in pauses, as a phone does.</b> That count
    /// is the same for an address nobody registered: sign-in keeps one for those too, so the number
    /// cannot be used to find out who has an account. The code and the description are
    /// <see cref="InvalidCredentials"/>'s, so a build of the app older than the count still reads.
    /// </para>
    /// </summary>
    public static Error WrongSignInDetails(int attemptsRemaining) =>
        InvalidCredentials.WithDetail(AttemptsRemainingDetail, attemptsRemaining);

    /// <summary>
    /// Signing in is paused after too many wrong passwords in a row (8 Dec 2026). A 429 with a
    /// <c>Retry-After</c>, which the app counts down.
    /// <para>
    /// <b>The right password gets this too, so it says nothing about the password.</b> No password is
    /// checked during a pause, and an address with no account pauses the same way. That is what keeps
    /// the 429 from being the oracle it was before 7 Dec, when a pause answered only the right
    /// password with it and a wrong one with a 401.
    /// </para>
    /// </summary>
    public static Error SignInPaused(TimeSpan wait)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes));

        return Error.RateLimited(
                "Identity.User.SignInPaused",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"Too many attempts. Try again in {minutes} {(minutes == 1 ? "minute" : "minutes")}."))
            .WithRetryAfter(wait);
    }

    public static readonly Error PhoneNotVerified =
        Error.Forbidden("Identity.User.PhoneNotVerified", "The phone number on this account has not been verified.");

    public static readonly Error PhoneAlreadyVerified =
        Error.Conflict("Identity.User.PhoneAlreadyVerified", "The phone number on this account is already verified.");

    public static readonly Error EmailVerificationAddressChanged =
        Error.Conflict("Identity.User.EmailVerificationAddressChanged", "This link was sent to an email address that is no longer on the account.");

    public static readonly Error EmailChangeSameAddress =
        Error.Validation("Identity.User.EmailChangeSameAddress", "That is already the email address on your account.");

    public static readonly Error PhoneChangeSameNumber =
        Error.Validation("Identity.User.PhoneChangeSameNumber", "That is already the phone number on your account.");

    public static readonly Error NoEmailOnAccount =
        Error.Validation("Identity.User.NoEmailOnAccount", "There is no email address on this account to verify.");

    public static readonly Error EmailNotVerified =
        Error.Forbidden("Identity.User.EmailNotVerified", "The email address on this account has not been verified.");

    public static readonly Error EmailAlreadyVerified =
        Error.Conflict("Identity.User.EmailAlreadyVerified", "The email address on this account is already verified.");

    public static readonly Error AccountLocked =
        Error.Forbidden("Identity.User.AccountLocked", "This account is locked. Complete account recovery to restore access.");

    public static readonly Error AccountDisabled =
        Error.Forbidden("Identity.User.AccountDisabled", "This account has been disabled.");

    public static readonly Error AuthenticationNotAllowed =
        Error.Forbidden("Identity.User.AuthenticationNotAllowed", "This account cannot sign in in its current state.");

    /// <summary>
    /// The member asked for the account to be deleted and the wait has not ended (21 Dec 2026). Every
    /// token and refresh meets this; signing in with the password never does, because sign-in is how
    /// the deletion is cancelled.
    /// </summary>
    public static readonly Error AccountDeletionScheduled =
        Error.Forbidden("Identity.User.AccountDeletionScheduled", "This account is waiting to be deleted. Sign in again to keep it.");

    public static readonly Error AccountDeletionNotScheduled =
        Error.Conflict("Identity.User.AccountDeletionNotScheduled", "This account is not waiting to be deleted.");

    /// <summary>
    /// The account exists and its phone was never confirmed: the first code was never sent, so
    /// it is still <c>RegistrationStarted</c> (16 Dec 2026). Answered only once the password is
    /// proved, so it tells nobody else anything. The member asks for a code
    /// (<c>POST /auth/resend-otp</c>) and confirms it (<c>POST /auth/verify-phone</c>).
    /// </summary>
    public static readonly Error PhoneNotConfirmed =
        Error.Forbidden("Identity.User.PhoneNotConfirmed", "Confirm your phone number to finish signing up.");

    public static readonly Error SamePassword =
        Error.Validation("Identity.User.SamePassword", "The new password must differ from the current password.");

    public static readonly Error PasswordPreviouslyUsed =
        Error.Validation("Identity.User.PasswordPreviouslyUsed", "This password has been used recently. Choose a different one.");

    public static readonly Error IncorrectCurrentPassword =
        Error.Validation("Identity.User.IncorrectCurrentPassword", "The current password is incorrect.");

    public static readonly Error VerificationAlreadyRequested =
        Error.Conflict("Identity.User.VerificationAlreadyRequested", "A verification request is already in progress.");

    public static readonly Error NotEligibleForVerification =
        Error.Forbidden("Identity.User.NotEligibleForVerification", "This account cannot request verification in its current state.");

    public static Error AuthenticationMethodNotSupported(string method) =>
        Error.Validation(
            "Identity.User.AuthenticationMethodNotSupported",
            $"'{method}' is not a sign-in method this platform offers.");

    public static Error InvalidStateTransition(AccessState from, AccessState to) =>
        Error.Conflict(
            "Identity.User.InvalidStateTransition",
            $"An account cannot move from '{from.Name}' to '{to.Name}'.");
}
