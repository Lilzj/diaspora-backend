namespace Diaspora.Persistence.Identity.Configurations;

/// <summary>
/// Table and schema names for the identity module.
/// <para>
/// Identity tables live in their own schema so the modular monolith's boundary is visible
/// in the database as well as in the code — and so extracting the module later is a schema
/// move rather than an archaeology exercise.
/// </para>
/// </summary>
public static class IdentitySchema
{
    public const string Name = "identity";

    public const string Users = "users";
    public const string PasswordHistory = "user_password_history";
    public const string Sessions = "user_sessions";
    public const string RefreshTokens = "refresh_tokens";
    public const string Devices = "user_devices";
    public const string OtpChallenges = "otp_challenges";

    /// <summary>Step-up proofs: which session re-proved itself, for what, until when (BSEC-007).</summary>
    public const string StepUpGrants = "step_up_grants";
    public const string SecurityEvents = "security_events";
    public const string AccountActionProposals = "account_action_proposals";

    /// <summary>Which version of the Terms and of the Privacy Policy each member agreed to.</summary>
    public const string Agreements = "agreements";

    /// <summary>Which erased accounts have to be gone through again, and when.</summary>
    public const string ErasureFollowUps = "erasure_follow_ups";

    /// <summary>The addresses and numbers nobody may open an account with for now, as fingerprints.</summary>
    public const string BannedContacts = "banned_contacts";
}
