namespace Diaspora.Modules.Financial.Extensibility.Gateways;

/// <summary>
/// What a provider can tell about a payment. Each adapter translates into these words, and the platform acts on no
/// others: a word that only one side knows is news that nobody hears (1 Jan 2027).
/// </summary>
public static class PaymentEventKinds
{
    /// <summary>The provider holds the money, and has not taken it.</summary>
    public const string Authorized = "authorized";

    /// <summary>The provider has taken the money.</summary>
    public const string Captured = "captured";

    /// <summary>The payment did not go through.</summary>
    public const string Failed = "failed";

    /// <summary>Nothing will be paid any more, or what was held has gone back.</summary>
    public const string Cancelled = "cancelled";

    public const string Settled = "settled";

    public const string Refunded = "refunded";
}
