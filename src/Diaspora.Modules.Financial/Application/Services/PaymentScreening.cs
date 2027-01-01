using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Extensibility.Fraud;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// Has the fraud assessors look at a payment before it is made.
/// <para>
/// <b>The strictest decision wins.</b> Assessors are additive, so a future model runs alongside the shipped velocity
/// rules rather than replacing them. A refusal is a 403 naming the fraud code, so support can tell it apart from a
/// decline.
/// </para>
/// </summary>
public sealed class PaymentScreening
{
    private readonly IEnumerable<IFraudAssessor> _assessors;
    private readonly IPaymentIntentRepository _intents;
    private readonly FinancialAuthorizationService _authorization;
    private readonly IClock _clock;

    public PaymentScreening(
        IEnumerable<IFraudAssessor> assessors,
        IPaymentIntentRepository intents,
        FinancialAuthorizationService authorization,
        IClock clock)
    {
        _assessors = assessors;
        _intents = intents;
        _authorization = authorization;
        _clock = clock;
    }

    /// <summary>Why a payment cannot be taken, or success when it can.</summary>
    public async Task<Result> CheckAsync(
        Guid payerUserId,
        Money amount,
        PaymentMethodKind methodKind,
        SubjectReference? subject,
        string? countryCode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(amount);

        var now = _clock.UtcNow;
        var recent = await _intents.ListByPayerAsync(payerUserId, null, 50, cancellationToken);

        var context = new FraudContext
        {
            PayerUserId = payerUserId,
            Amount = amount,
            MethodKind = methodKind,
            Subject = subject,
            CountryCode = countryCode,
            RecentAttemptCount = recent.Count(intent => intent.CreatedAt >= now.AddHours(-1)),
            RecentVolumeMinorUnits = recent
                .Where(intent => intent.CapturedAt >= now.AddDays(-1))
                .Sum(intent => intent.CapturedMinorUnits),
            IsVerified = _authorization.Has(FinancialPermissions.PaymentsManage),
            AsOf = now
        };

        foreach (var assessor in _assessors)
        {
            if ((await assessor.AssessAsync(context, cancellationToken)).Decision == FraudDecision.Refuse)
            {
                return Result.Failure(Error.Forbidden(
                    FinancialErrorCodes.FraudRefused,
                    "This payment cannot be taken right now. Contact support if you think that is wrong."));
            }
        }

        return Result.Success();
    }
}
