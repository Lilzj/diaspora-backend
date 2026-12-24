namespace Diaspora.Modules.Marketplace.Contracts.V1.Requests;

/// <summary>
/// Asks Trust to vouch for a seller or a listing.
/// <para>
/// <b>It carries evidence by reference and says nothing about an outcome.</b> Approval, rejection,
/// revocation and badge assignment are Trust's alone; this module can only ask, and the response
/// it gets back is a case identifier rather than a decision.
/// </para>
/// </summary>
public sealed record SubmitVerificationRequest
{
    /// <summary>
    /// Media identifiers for the supporting documents. Uploaded through Media beforehand.
    /// <para>
    /// These do not say what they are, so each is taken for what such a check is usually proved with: a business
    /// registration, or an identity card for somebody who sells as themselves. For a listing it could be a receipt or
    /// only a photo of the serial number, so what is sent for one has to be named in <see cref="Documents"/>.
    /// </para>
    /// </summary>
    public IReadOnlyList<Guid>? EvidenceMediaIds { get; init; }

    /// <summary>The papers, each with what it is (24 Dec 2026).</summary>
    public IReadOnlyList<MarketplaceVerificationDocumentRequest>? Documents { get; init; }

    /// <summary>
    /// A photo of the seller's own face, as a Media identifier (24 Dec 2026). Somebody who sells as themselves is checked
    /// as a person, which takes one, unless Trust has approved their identity already. A business and a listing need
    /// none.
    /// </summary>
    public Guid? SelfieMediaId { get; init; }

    /// <summary>Anything the claimant wants the reviewer to read. Trust displays it, never parses it.</summary>
    public string? Notes { get; init; }
}
