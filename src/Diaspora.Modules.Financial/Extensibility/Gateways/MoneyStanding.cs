namespace Diaspora.Modules.Financial.Extensibility.Gateways;

/// <summary>Where the money for a payment is, as its provider says.</summary>
public enum MoneyStanding
{
    /// <summary>Nobody can tell: the provider did not answer, or said something that is not known here.</summary>
    Unknown = 0,

    /// <summary>The payer has it. Nobody paid, or what was held has gone back to them.</summary>
    WithPayer = 1,

    /// <summary>The provider holds it and has not taken it.</summary>
    Held = 2,

    /// <summary>The provider has taken it.</summary>
    Taken = 3
}
