namespace Diaspora.Modules.Trust.Domain;

/// <summary>Which checks verify the member, as opposed to something they run or do.</summary>
public static class MemberVerification
{
    /// <summary>
    /// Whether passing a check of this kind makes the member Verified, here and in Identity.
    /// <para>
    /// The other kinds speak for a business, a home or an organisation, or prove a phone number, an address or
    /// a job. Passing one does not verify the person, so losing one cannot end that.
    /// </para>
    /// <para>
    /// <b>The only list of these kinds.</b> Until 22 Dec 2026 each handler wrote out its own. The one for a lapse
    /// had left Identity out, and the one for a withdrawal had no list at all, so a landlord whose company check
    /// was withdrawn stopped being a verified member.
    /// </para>
    /// </summary>
    public static bool VerifiesTheMember(this VerificationType type) =>
        type is VerificationType.Diaspora or VerificationType.Identity or VerificationType.Country;
}
