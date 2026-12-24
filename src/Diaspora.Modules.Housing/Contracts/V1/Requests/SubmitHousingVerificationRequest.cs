namespace Diaspora.Modules.Housing.Contracts.V1.Requests;

/// <summary>
/// Asks Trust to verify a landlord or a property.
/// <para>
/// A request, never a decision. Housing lodges the claim and Trust decides; nothing in this module
/// can set a mark to verified.
/// </para>
/// </summary>
public sealed record SubmitHousingVerificationRequest
{
    /// <summary>
    /// Media assets Trust will show a reviewer. Identifiers, never bytes.
    /// <para>
    /// These do not say what they are, so each is taken for what such a check is usually proved with: a business
    /// registration, or an identity card for somebody who lets as themselves. There is no such paper for a home, which
    /// any of several proves, so what is sent for one has to be named in <see cref="Documents"/>.
    /// </para>
    /// </summary>
    public IReadOnlyList<Guid>? EvidenceMediaIds { get; init; }

    /// <summary>The papers, each with what it is (24 Dec 2026).</summary>
    public IReadOnlyList<HousingVerificationDocumentRequest>? Documents { get; init; }

    /// <summary>
    /// A photo of the landlord's own face, as a Media asset (24 Dec 2026). Somebody who lets as themselves is checked as
    /// a person, which takes one, unless Trust has approved their identity already. A business and a home need none.
    /// </summary>
    public Guid? SelfieMediaId { get; init; }

    /// <summary>Anything the claimant wants the reviewer to read.</summary>
    public string? Notes { get; init; }
}
