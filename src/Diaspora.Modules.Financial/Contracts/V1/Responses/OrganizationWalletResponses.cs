namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>What an organization has, for somebody who may see it (1 Jan 2027).</summary>
public sealed record OrganizationWalletResponse
{
    public required Guid OrganizationId { get; init; }

    public required string Name { get; init; }

    /// <summary>One for each currency that it was paid in. Empty when nobody has paid it yet.</summary>
    public required IReadOnlyList<WalletResponse> Wallets { get; init; }

    /// <summary>Whether the caller may move money into their own wallet now.</summary>
    public required bool CanTakeOut { get; init; }

    /// <summary>Why they may not, in words for them. Null when they may.</summary>
    public string? RefusalMessage { get; init; }
}

/// <summary>Something that changed what an organization has.</summary>
public sealed record OrganizationTransactionResponse
{
    public required TransactionResponse Transaction { get; init; }

    /// <summary>
    /// Who paid it, or who took money out. Null for the rest, and when their name cannot be told. Staff are never named.
    /// </summary>
    public PaymentPartyResponse? By { get; init; }
}
