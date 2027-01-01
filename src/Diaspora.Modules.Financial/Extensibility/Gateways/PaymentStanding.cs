namespace Diaspora.Modules.Financial.Extensibility.Gateways;

/// <summary>What has become of the money for a payment, whatever is written down here.</summary>
/// <param name="Money">Where it is.</param>
/// <param name="TakenMinorUnits">How much was taken, when the provider says so.</param>
public sealed record PaymentStanding(MoneyStanding Money, long? TakenMinorUnits = null)
{
    public static PaymentStanding Unknown { get; } = new(MoneyStanding.Unknown);

    public static PaymentStanding WithPayer { get; } = new(MoneyStanding.WithPayer);
}
