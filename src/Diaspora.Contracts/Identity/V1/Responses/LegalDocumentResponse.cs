namespace Diaspora.Contracts.Identity.V1.Responses;

/// <summary>One version of the Terms or of the Privacy Policy, without its words.</summary>
public sealed record LegalDocumentSummaryResponse
{
    /// <summary><c>terms</c> or <c>privacy</c>.</summary>
    public required string Document { get; init; }

    /// <summary>What to call it: "Terms of Service" or "Privacy Policy".</summary>
    public required string Title { get; init; }

    /// <summary>
    /// Which version this is. Sent back exactly as it came when the member agrees, because the record is about
    /// this version and no other.
    /// </summary>
    public required string Version { get; init; }

    public required DateOnly AppliesFrom { get; init; }

    /// <summary>
    /// True while no lawyer has approved the text. Say so wherever it is shown: it is not yet the agreement that
    /// governs anybody's use of Diaspora.
    /// </summary>
    public required bool IsDraft { get; init; }
}

/// <summary>One version of the Terms or of the Privacy Policy, word for word.</summary>
public sealed record LegalDocumentResponse
{
    /// <summary><c>terms</c> or <c>privacy</c>.</summary>
    public required string Document { get; init; }

    /// <summary>What to call it: "Terms of Service" or "Privacy Policy".</summary>
    public required string Title { get; init; }

    /// <summary>Which version this is. The words under one version never change.</summary>
    public required string Version { get; init; }

    public required DateOnly AppliesFrom { get; init; }

    /// <summary>
    /// True while no lawyer has approved the text. Say so wherever it is shown: it is not yet the agreement that
    /// governs anybody's use of Diaspora.
    /// </summary>
    public required bool IsDraft { get; init; }

    public required string Introduction { get; init; }

    public required IReadOnlyList<LegalDocumentSectionResponse> Sections { get; init; }
}

/// <summary>A heading and what is under it.</summary>
public sealed record LegalDocumentSectionResponse
{
    public required string Heading { get; init; }

    /// <summary>One entry per paragraph. An entry that starts with "• " is one line of a list.</summary>
    public required IReadOnlyList<string> Paragraphs { get; init; }
}
