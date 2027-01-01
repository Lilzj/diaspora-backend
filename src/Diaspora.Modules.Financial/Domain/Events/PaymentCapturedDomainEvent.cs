using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Financial.Domain.Events;

/// <summary>
/// The money is the platform's.
/// <para>
/// The event every downstream grant hangs off: a placement activates on capture, a subscription
/// starts on capture, a donation is receipted on capture. Nothing grants on authorisation, because
/// an authorisation can still fail.
/// </para>
/// </summary>
public sealed record PaymentCapturedDomainEvent : DomainEvent
{
    public required PaymentIntentId PaymentIntentId { get; init; }

    public required Guid PayerUserId { get; init; }

    /// <summary>
    /// The payer's financial identity. Carried so a deposit can be settled against the wallet on the
    /// intent's own account rather than one resolved again from the payer — which is the difference
    /// between "the account this payment was opened against" and "whichever account this user has
    /// now".
    /// </summary>
    public required FinancialAccountId AccountId { get; init; }

    /// <summary>Where the money landed: the platform's revenue, or the payer's own balance.</summary>
    public required PaymentPurpose Purpose { get; init; }

    public PaymentMethodKind MethodKind { get; init; }

    public required long AmountMinorUnits { get; init; }

    public required string Currency { get; init; }

    public MonetizationSubjectType? SubjectType { get; init; }

    public Guid? SubjectId { get; init; }

    public string? Provider { get; init; }

    public string? ExternalReference { get; init; }

    public string? CountryCode { get; init; }

    public required DateTimeOffset CapturedAt { get; init; }

    /// <summary>
    /// Whether the payment had failed, been stopped or run out before its money came. Whatever it was for may not be
    /// waiting for it any more.
    /// </summary>
    public bool EndedBefore { get; init; }

    /// <summary>How many digits of the amount are behind the point.</summary>
    public int Exponent { get; init; } = ValueObjects.Money.DefaultExponent;

    /// <summary>Whoever a direct payment went to. Null for any other.</summary>
    public PaymentPayee? Payee { get; init; }

    /// <summary>What was paid for, as it reads on a statement.</summary>
    public string? Description { get; init; }
}
