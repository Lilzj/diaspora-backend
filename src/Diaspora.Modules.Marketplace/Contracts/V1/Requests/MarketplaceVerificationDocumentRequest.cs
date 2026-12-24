namespace Diaspora.Modules.Marketplace.Contracts.V1.Requests;

/// <summary>One paper sent with an ask for verification, and what it is (24 Dec 2026).</summary>
public sealed record MarketplaceVerificationDocumentRequest
{
    /// <summary>The Media asset. An identifier, never bytes.</summary>
    public required Guid MediaId { get; init; }

    /// <summary>
    /// Trust's <c>VerificationDocumentType</c> name, such as <c>Passport</c> for somebody who sells as themselves. A
    /// listing is proved by <c>ProofOfOwnership</c>, a receipt or a registration certificate, and a
    /// <c>SerialNumberPhoto</c> can be added to it. Left out, it is read as in
    /// <see cref="SubmitVerificationRequest.EvidenceMediaIds"/>.
    /// </summary>
    public string? DocumentType { get; init; }
}
