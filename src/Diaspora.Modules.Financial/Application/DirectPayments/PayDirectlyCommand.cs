using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using FluentValidation;

namespace Diaspora.Modules.Financial.Application.DirectPayments;

/// <summary>
/// Pays another member for something they offer, from the caller's wallet into theirs (owner, 1 Jan 2027).
/// <para>
/// <b>It does not say who is paid, or how much.</b> Both are asked of the module that owns what is paid for.
/// <see cref="Amount"/> and <see cref="Currency"/> are what the caller was shown, and the payment is refused when that is
/// not the price any more.
/// </para>
/// </summary>
[RequirePermission(FinancialPermissions.PaymentsManage)]
[Transactional(Reason =
    "The money leaves one wallet, reaches the other and what was paid for is handed over, or none of it happens.")]
[Auditable(Action = "financial.direct_payment.pay")]
public sealed record PayDirectlyCommand : ICommand<PaymentIntentResponse>
{
    public required string SubjectType { get; init; }

    public required Guid SubjectId { get; init; }

    public required decimal Amount { get; init; }

    public required string Currency { get; init; }

    public required string IdempotencyKey { get; init; }
}

public sealed class PayDirectlyCommandValidator : AbstractValidator<PayDirectlyCommand>
{
    public PayDirectlyCommandValidator()
    {
        RuleFor(command => command.SubjectType).NotEmpty();
        RuleFor(command => command.SubjectId).NotEmpty();
        RuleFor(command => command.Amount).GreaterThan(0m);

        RuleFor(command => command.Currency)
            .NotEmpty()
            .Length(3)
            .WithMessage("A currency is three ISO 4217 letters.");

        RuleFor(command => command.IdempotencyKey)
            .NotEmpty()
            .WithMessage("A payment needs a key, so that sending it twice pays once.")
            .MaximumLength(Domain.Policies.FinancialLimits.MaxReferenceLength);
    }
}
