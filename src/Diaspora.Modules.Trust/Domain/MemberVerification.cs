namespace Diaspora.Modules.Trust.Domain;

/// <summary>Which checks verify the member, and which are about something they run or offer.</summary>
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

    /// <summary>
    /// Whether a check of this kind is about one page, a home, an item on sale or the name on a page, and not about its
    /// owner (24 Dec 2026).
    /// <para>
    /// The badge is the page's. Its owner is given nothing for it, no badge, no points and no step up, so there is
    /// nothing to take from them when it is withdrawn, and one page answers for no other. An organisation's and a
    /// business's check still badge whoever asked for them.
    /// </para>
    /// </summary>
    public static bool IsAboutAPage(this VerificationType type) =>
        type is VerificationType.HousingListing or VerificationType.MarketplaceListing or VerificationType.PageName;
}
