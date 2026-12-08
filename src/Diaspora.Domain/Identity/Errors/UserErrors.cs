using System.Globalization;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Policies;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Domain.Identity.Errors;

/// <summary>
/// Typed failures the <c>User</c> aggregate can return.
/// <para>
/// Authentication failures are deliberately coarse: <see cref="SignInRefused"/> is returned for
/// an unknown address, a wrong password and a sign-in tried while it is paused alike, so the API
/// cannot be used to enumerate which addresses are registered or to learn that a guess was right.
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
    /// What password sign-in answers to every refusal: an unknown address, a wrong password, and any
    /// password at all while signing in is paused.
    /// <para>
    /// <b>One answer for all three, and the pause is the reason it is a method</b> (7 Dec 2026). A
    /// pause used to answer the right password with 429 "Try again in 900 seconds" and a wrong one
    /// with this, which told whoever was guessing the moment they had it. Now nothing about a refusal
    /// says which it was — and so it states the rule instead, with the configured numbers, because a
    /// member whose right password is refused during a pause has no other way to learn why. The
    /// account's owner is told the specifics privately, by the security notice a pause sends.
    /// </para>
    /// <para>
    /// The code is <see cref="InvalidCredentials"/>'s, unchanged: only the wording grew.
    /// </para>
    /// </summary>
    public static Error SignInRefused(LockoutPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);

        var attempts = policy.MaxFailedAttempts;
        var minutes = (int)Math.Ceiling(policy.LockoutDuration.TotalMinutes);

        return Error.Unauthorized(
            "Identity.User.InvalidCredentials",
            string.Create(
                CultureInfo.InvariantCulture,
                $"Those sign-in details are not right. After {attempts} wrong {(attempts == 1 ? "password" : "passwords in a row")}, signing in pauses for {minutes} {(minutes == 1 ? "minute" : "minutes")}."));
    }

    public static readonly Error PhoneNotVerified =
        Error.Forbidden("Identity.User.PhoneNotVerified", "The phone number on this account has not been verified.");

    public static readonly Error PhoneAlreadyVerified =
        Error.Conflict("Identity.User.PhoneAlreadyVerified", "The phone number on this account is already verified.");

    public static readonly Error EmailVerificationAddressChanged =
        Error.Conflict("Identity.User.EmailVerificationAddressChanged", "This link was sent to an email address that is no longer on the account.");

    public static readonly Error EmailChangeSameAddress =
        Error.Validation("Identity.User.EmailChangeSameAddress", "That is already the email address on your account.");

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
