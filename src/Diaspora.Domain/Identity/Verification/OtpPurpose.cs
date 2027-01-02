namespace Diaspora.Domain.Identity.Verification;

/// <summary>
/// What a one-time code authorises. A code minted for one purpose can never be
/// redeemed for another — lookups are always scoped by purpose.
/// </summary>
public enum OtpPurpose
{
    /// <summary>Confirms the phone number given at registration.</summary>
    PhoneVerification = 0,

    /// <summary>Authorises a password reset through account recovery.</summary>
    PasswordReset = 1,

    /// <summary>Authorises recovery of a hard-locked account.</summary>
    AccountRecovery = 2,

    /// <summary>
    /// Confirms that a signed-in member is taking money out.
    /// <para>
    /// This and <see cref="PayoutDestination"/> were one purpose, so a code could not say what it was for. Each has its
    /// own now: the text names it, and the code confirms that and nothing else.
    /// </para>
    /// </summary>
    Withdrawal = 3,

    /// <summary>
    /// Authorises a passwordless sign-in. The frontend's primary sign-in is a code sent to
    /// the member's phone; this is the purpose that code is minted under, kept distinct
    /// from <see cref="PhoneVerification"/> so a registration code can never be replayed as
    /// a sign-in and vice versa.
    /// </summary>
    SignIn = 4,

    /// <summary>
    /// Proves a signed-in member holds the number they want to move their account to (20 Dec 2026).
    /// <para>
    /// The one purpose whose code does not go to the number on the account: the challenge is bound
    /// to the new number, and the code can confirm only that number. Kept apart from
    /// <see cref="PhoneVerification"/>, which promotes an account at registration, so neither code
    /// can be spent as the other. Stored by name, like every purpose, so the number is for order.
    /// </para>
    /// </summary>
    PhoneChange = 5,

    /// <summary>Confirms that a signed-in member is changing where their money is paid out.</summary>
    PayoutDestination = 6
}
