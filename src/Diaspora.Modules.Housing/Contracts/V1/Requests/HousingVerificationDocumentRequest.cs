namespace Diaspora.Modules.Housing.Contracts.V1.Requests;

/// <summary>One paper sent with an ask for verification, and what it is (24 Dec 2026).</summary>
public sealed record HousingVerificationDocumentRequest
{
    /// <summary>The Media asset. An identifier, never bytes.</summary>
    public required Guid MediaId { get; init; }

    /// <summary>
    /// Trust's <c>VerificationDocumentType</c> name. A home is proved by a <c>TitleDeed</c>, an
    /// <c>AgreementAllowingLetting</c> or an <c>OwnerOnlyTaxBill</c>, and a <c>UtilityBill</c> can be added to one of
    /// them. Left out, it is read as in <see cref="SubmitHousingVerificationRequest.EvidenceMediaIds"/>.
    /// </summary>
    public string? DocumentType { get; init; }
}
