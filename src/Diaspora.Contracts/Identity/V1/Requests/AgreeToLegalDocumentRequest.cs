namespace Diaspora.Contracts.Identity.V1.Requests;

/// <summary>That the member agrees to a text they were shown.</summary>
public sealed record AgreeToLegalDocumentRequest
{
    /// <summary><c>terms</c> or <c>privacy</c>.</summary>
    public required string Document { get; init; }

    /// <summary>The version that was on the screen, exactly as it was served.</summary>
    public required string Version { get; init; }
}

/// <summary>A text that was on the sign-up screen when the member made the account.</summary>
public sealed record AgreedLegalDocument
{
    /// <summary><c>terms</c> or <c>privacy</c>.</summary>
    public string? Document { get; init; }

    /// <summary>The version that was on the screen, exactly as it was served.</summary>
    public string? Version { get; init; }
}
