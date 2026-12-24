namespace Diaspora.Modules.Notifications.Application.Consumers.Identity;

/// <summary>
/// The state of an account, as it ends the sentence "Your account is now …" (24 Dec 2026). Identity publishes its
/// own names for them, and "Your Diaspora account is now PhoneVerificationPending" was the first thing that every
/// new member read.
/// </summary>
internal static class StateOfAccount
{
    public static string InWords(string state) => state switch
    {
        "RegistrationStarted" => "waiting for you to finish signing up",
        "PhoneVerificationPending" => "waiting for you to confirm your phone number",
        "LimitedAccess" => "on limited access",
        "VerificationPending" => "waiting to be verified",
        "VerificationUnderReview" => "being reviewed for verification",
        "Verified" => "verified",
        "Suspended" => "suspended",
        "Locked" => "locked",
        "Disabled" => "disabled",

        // For a name this does not know. A test holds every state that Identity has to words of its own.
        _ => "in a different state"
    };
}
