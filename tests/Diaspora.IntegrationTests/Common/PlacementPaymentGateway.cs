using System.Collections.Concurrent;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Infrastructure.Gateways;
using Microsoft.Extensions.Logging.Abstractions;

namespace Diaspora.IntegrationTests.Common;

/// <summary>What a provider has done with the money for a payment, whatever is written down here.</summary>
public enum MoneyAtProvider
{
    /// <summary>It holds the money, and lets go of it when it is asked to.</summary>
    Held,

    /// <summary>It has taken the money.</summary>
    Taken,

    /// <summary>It held the money for as long as it may, and has given it back.</summary>
    Lapsed,

    /// <summary>Nobody can tell, because it does not answer.</summary>
    Unknown
}

/// <summary>
/// The simulated provider, which can have done more with the money for a payment than anybody here knows
/// (24 Dec 2026).
/// </summary>
public sealed class PlacementPaymentGateway : IPaymentGateway
{
    private readonly SimulatedPaymentGateway _simulated = new(NullLogger<SimulatedPaymentGateway>.Instance);
    private readonly ConcurrentDictionary<Guid, MoneyAtProvider> _money = new();
    private readonly ConcurrentQueue<PaymentGatewayRequest> _captures = new();
    private readonly ConcurrentQueue<PaymentGatewayRequest> _refunds = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentQueue<Func<Task<PaymentGatewayResult>>>> _answers = new();

    public string Provider => _simulated.Provider;

    public IReadOnlySet<PaymentMethodKind> SupportedMethods => _simulated.SupportedMethods;

    public IReadOnlySet<string> SupportedCurrencies => _simulated.SupportedCurrencies;

    public bool SupportsSeparateAuthorization => _simulated.SupportsSeparateAuthorization;

    /// <summary>For every payment that a test says nothing about, the provider holds the money.</summary>
    public void Has(Guid payment, MoneyAtProvider money) => _money[payment] = money;

    /// <summary>What it was asked to take for a payment, in the order it was asked.</summary>
    public IReadOnlyList<PaymentGatewayRequest> CapturesOf(Guid payment) =>
        [.. _captures.Where(request => request.PaymentIntentId == payment)];

    /// <summary>What it was asked to give back of a payment, in the order it was asked.</summary>
    public IReadOnlyList<PaymentGatewayRequest> RefundsOf(Guid payment) =>
        [.. _refunds.Where(request => request.PaymentIntentId == payment)];

    /// <summary>
    /// What it does the next time it is asked for some of a payment back. It gives the money back, and says so, for
    /// every one that a test says nothing about.
    /// </summary>
    public void AnswersNextRefund(Guid payment, Func<Task<PaymentGatewayResult>> answer) =>
        _answers.GetOrAdd(payment, _ => new()).Enqueue(answer);

    public void AnswersNextRefund(Guid payment, PaymentGatewayResult answer) =>
        AnswersNextRefund(payment, () => Task.FromResult(answer));

    public Task<PaymentGatewayResult> AuthorizeAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        _simulated.AuthorizeAsync(request, cancellationToken);

    /// <summary>One that has taken the money says so again, and does not take it twice.</summary>
    public Task<PaymentGatewayResult> CaptureAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default)
    {
        _captures.Enqueue(request);

        return MoneyFor(request) switch
        {
            MoneyAtProvider.Lapsed => Refused(),
            MoneyAtProvider.Unknown => Silent(),
            _ => _simulated.CaptureAsync(request, cancellationToken)
        };
    }

    public Task<PaymentGatewayResult> CancelAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        MoneyFor(request) switch
        {
            MoneyAtProvider.Taken or MoneyAtProvider.Lapsed => Refused(),
            MoneyAtProvider.Unknown => Silent(),
            _ => _simulated.CancelAsync(request, cancellationToken)
        };

    public Task<PaymentGatewayResult> RefundAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        _refunds.Enqueue(request);

        return _answers.TryGetValue(request.PaymentIntentId, out var answers) && answers.TryDequeue(out var answer)
            ? answer()
            : _simulated.RefundAsync(request, cancellationToken);
    }

    private MoneyAtProvider MoneyFor(PaymentGatewayRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _money.TryGetValue(request.PaymentIntentId, out var money) ? money : MoneyAtProvider.Held;
    }

    private static Task<PaymentGatewayResult> Refused() =>
        Task.FromResult(PaymentGatewayResult.Declined("not_held", "The provider does not hold that money."));

    private static Task<PaymentGatewayResult> Silent() =>
        Task.FromResult(PaymentGatewayResult.Unavailable("The provider does not answer."));
}
