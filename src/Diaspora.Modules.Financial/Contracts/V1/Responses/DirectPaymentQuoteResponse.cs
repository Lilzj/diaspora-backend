namespace Diaspora.Modules.Financial.Contracts.V1.Responses;

/// <summary>
/// What the caller would pay another member for something, and whether they can (1 Jan 2027). Asked before a page offers
/// to pay.
/// </summary>
public sealed record DirectPaymentQuoteResponse
{
    public required string SubjectType { get; init; }

    public required Guid SubjectId { get; init; }

    /// <summary>What is paid for, as it will read on both statements.</summary>
    public required string Description { get; init; }

    /// <summary>The member who would get the money. Null when an organization would.</summary>
    public Guid? PayeeUserId { get; init; }

    /// <summary>The organization that would get the money. Null when a member would.</summary>
    public Guid? PayeeOrganizationId { get; init; }

    /// <summary>What it costs, or null when it has no price that is paid here.</summary>
    public MoneyResponse? Price { get; init; }

    /// <summary>What the caller has in that currency. Null when there is no price.</summary>
    public MoneyResponse? Balance { get; init; }

    /// <summary>How much is missing for it. Null when the balance covers it, or when there is no price.</summary>
    public MoneyResponse? Shortfall { get; init; }

    /// <summary>Whether they can pay, as soon as their balance covers it.</summary>
    public required bool CanPay { get; init; }

    /// <summary>Why they cannot. A code that stays the same, for a client to act on.</summary>
    public string? RefusalCode { get; init; }

    /// <summary>The same in words, for a person.</summary>
    public string? RefusalMessage { get; init; }

    /// <summary>The caller's last payment for it, unless all of that went back. Null when there is none.</summary>
    public PaymentIntentResponse? Payment { get; init; }
}
