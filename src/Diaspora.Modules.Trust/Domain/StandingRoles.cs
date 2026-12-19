namespace Diaspora.Modules.Trust.Domain;

/// <summary>
/// The roles a country standing displays, in sentence case like the app's own level labels
/// ("Verified resident", "Trusted contributor").
/// <para>
/// <b>Stored, not computed on read.</b> <see cref="CountryStanding.Role"/> is written when a standing
/// changes, so rows written before these words changed (19 Dec 2026) still held "Verified Resident".
/// <c>docs/migrations/2026-12-19-standing-roles-in-sentence-case.sql</c> moves them, and
/// <c>StandingRolesTests</c> holds that script to this list, word for word.
/// </para>
/// </summary>
public static class StandingRoles
{
    public const string DiasporaMember = "Diaspora member";

    public const string VerifiedResident = "Verified resident";

    public const string TrustedContributor = "Trusted contributor";

    public const string CommunityExpert = "Community expert";

    public const string CommunityAmbassador = "Community ambassador";

    /// <summary>Replaces the residency roles once a member has left; earned roles stay.</summary>
    public const string FormerResident = "Former resident";

    /// <summary>Every role a standing can display.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        DiasporaMember,
        VerifiedResident,
        TrustedContributor,
        CommunityExpert,
        CommunityAmbassador,
        FormerResident
    ];
}
