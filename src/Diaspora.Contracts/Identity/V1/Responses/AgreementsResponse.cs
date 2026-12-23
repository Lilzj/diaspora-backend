namespace Diaspora.Contracts.Identity.V1.Responses;

/// <summary>What a member agreed to, and what there is to ask them.</summary>
public sealed record AgreementsResponse
{
    /// <summary>Everything they agreed to, the latest first. Earlier versions stay in it.</summary>
    public required IReadOnlyList<AgreementResponse> Agreed { get; init; }

    /// <summary>
    /// The versions to show and ask about. Empty for a member who is up to date. Nothing on the platform is
    /// refused to a member while something is in it.
    /// </summary>
    public required IReadOnlyList<LegalDocumentSummaryResponse> Waiting { get; init; }
}

/// <summary>One version of one text that a member agreed to.</summary>
public sealed record AgreementResponse
{
    /// <summary><c>terms</c> or <c>privacy</c>.</summary>
    public required string Document { get; init; }

    /// <summary>What to call it: "Terms of Service" or "Privacy Policy".</summary>
    public required string Title { get; init; }

    public required string Version { get; init; }

    /// <summary>True when the text they agreed to was a draft.</summary>
    public required bool IsDraft { get; init; }

    public required DateTimeOffset AgreedAt { get; init; }

    /// <summary><c>sign-up</c>, or <c>sign-in</c> for a member who was asked later.</summary>
    public required string Where { get; init; }
}
