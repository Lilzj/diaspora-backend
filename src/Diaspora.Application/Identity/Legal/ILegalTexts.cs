using Diaspora.Domain.Identity.Agreements;

namespace Diaspora.Application.Identity.Legal;

/// <summary>
/// The Terms and the Privacy Policy in every version, which of them applies today, and who still has to be asked.
/// </summary>
public interface ILegalTexts
{
    /// <summary>The version of each document that applies today, the Terms first.</summary>
    IReadOnlyList<LegalText> Current();

    /// <summary>One version of one document, whether or not it applies today, or null when there is none.</summary>
    LegalText? Find(string document, string version);

    /// <summary>
    /// What to ask a member who agreed to these. Empty for a member who is up to date, and for everybody while
    /// there are only drafts.
    /// </summary>
    IReadOnlyList<LegalText> WaitingFor(IReadOnlyCollection<MemberAgreement> agreed);
}
