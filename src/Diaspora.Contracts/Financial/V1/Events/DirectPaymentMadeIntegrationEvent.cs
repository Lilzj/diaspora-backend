using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Financial.V1.Events;

/// <summary>
/// One member paid another from their wallet (1 Jan 2027). The money is in the other wallet by the time this is told.
/// <para>
/// Told beside <see cref="PaymentCapturedIntegrationEvent"/>, which says that somebody's payment went through and not to
/// whom.
/// </para>
/// </summary>
public sealed record DirectPaymentMadeIntegrationEvent : IntegrationEvent
{
    public required Guid PaymentIntentId { get; init; }

    public required Guid PayerUserId { get; init; }

    /// <summary>The member who was paid. Null when it was not a member.</summary>
    public Guid? PayeeUserId { get; init; }

    public required long AmountMinorUnits { get; init; }

    public required string Currency { get; init; }

    /// <summary>How many of its digits are behind the point.</summary>
    public required int Exponent { get; init; }

    public string? SubjectType { get; init; }

    public Guid? SubjectId { get; init; }

    /// <summary>What was paid for, as it reads on a statement.</summary>
    public required string Description { get; init; }

    public required DateTimeOffset PaidAt { get; init; }
}
