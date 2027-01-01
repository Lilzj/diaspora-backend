namespace Diaspora.Modules.Creator.Domain.Earnings;

/// <summary>
/// What an earning came from, as <see cref="CreatorEarning.SourceReference"/> writes it. One place, because it is
/// written when somebody pays and read again when their money goes back.
/// </summary>
public static class CreatorEarningReference
{
    private const string Gift = "donation.completed:";
    private const string Purchase = "purchase.completed:";

    public static string ForGift(Guid donationId) => $"{Gift}{donationId:N}";

    public static string ForPurchase(Guid purchaseId) => $"{Purchase}{purchaseId:N}";

    /// <summary>The gift or the purchase. Null for an earning that nobody paid for, such as a bonus.</summary>
    public static Guid? PaidFor(string reference)
    {
        ArgumentNullException.ThrowIfNull(reference);

        var id = reference.StartsWith(Gift, StringComparison.Ordinal) ? reference[Gift.Length..]
            : reference.StartsWith(Purchase, StringComparison.Ordinal) ? reference[Purchase.Length..]
            : null;

        return Guid.TryParse(id, out var paidFor) ? paidFor : null;
    }
}
