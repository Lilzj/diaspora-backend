using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Contracts.V1.Responses;

namespace Diaspora.Modules.Financial.Application.Payments;

/// <summary>
/// Stops a payment before any money moved.
/// <para>
/// Refused once captured. Cancelling a captured payment is a refund, and one method meaning both
/// would give the platform two names for an operation whose accounting is entirely different.
/// </para>
/// <para>
/// Transactional, because the provider can say that it has taken the money already. That is written down then.
/// </para>
/// </summary>
[RequirePermission(FinancialPermissions.PaymentsManage)]
[Transactional(Reason = "Money that turns out to have been taken is posted to the ledger; both or neither.")]
[Auditable(Action = "financial.payment.cancel")]
public sealed record CancelPaymentCommand : ICommand<PaymentIntentResponse>
{
    public required Guid PaymentIntentId { get; init; }
}
