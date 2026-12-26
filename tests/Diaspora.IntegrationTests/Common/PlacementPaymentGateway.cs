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

    public string Provider => _simulated.Provider;

    public IReadOnlySet<PaymentMethodKind> SupportedMethods => _simulated.SupportedMethods;

    public IReadOnlySet<string> SupportedCurrencies => _simulated.SupportedCurrencies;

    public bool SupportsSeparateAuthorization => _simulated.SupportsSeparateAuthorization;

    /// <summary>For every payment that a test says nothing about, the provider holds the money.</summary>
    public void Has(Guid payment, MoneyAtProvider money) => _money[payment] = money;

    public Task<PaymentGatewayResult> AuthorizeAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        _simulated.AuthorizeAsync(request, cancellationToken);

    /// <summary>One that has taken the money says so again, and does not take it twice.</summary>
    public Task<PaymentGatewayResult> CaptureAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        MoneyFor(request) switch
        {
            MoneyAtProvider.Lapsed => Refused(),
            MoneyAtProvider.Unknown => Silent(),
            _ => _simulated.CaptureAsync(request, cancellationToken)
        };

    public Task<PaymentGatewayResult> CancelAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        MoneyFor(request) switch
        {
            MoneyAtProvider.Taken or MoneyAtProvider.Lapsed => Refused(),
            MoneyAtProvider.Unknown => Silent(),
            _ => _simulated.CancelAsync(request, cancellationToken)
        };

    public Task<PaymentGatewayResult> RefundAsync(
        PaymentGatewayRequest request, CancellationToken cancellationToken = default) =>
        _simulated.RefundAsync(request, cancellationToken);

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
