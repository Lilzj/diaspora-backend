using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.ValueObjects;

namespace Diaspora.Modules.Financial.Domain.Purchases;

/// <summary>Retrieval and staging for purchases.</summary>
public interface IMonetizationPurchaseRepository
{
    void Add(MonetizationPurchase purchase);

    void Update(MonetizationPurchase purchase);

    Task<MonetizationPurchase?> FindAsync(
        MonetizationPurchaseId purchaseId, CancellationToken cancellationToken = default);

    Task<MonetizationPurchase?> FindByPaymentIntentAsync(
        PaymentIntentId paymentIntentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A buyer's purchases, cursor-paged.
    /// <para>
    /// Excluded by identity at the boundary instant rather than by a strict timestamp comparison —
    /// two purchases made in one request share a <c>CreatedAt</c>, and a strict cursor drops
    /// whichever did not fit on the page. ADR-017.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<MonetizationPurchase>> ListByBuyerAsync(
        Guid buyerUserId,
        PurchaseStatus? status,
        DateTimeOffset? before,
        IReadOnlyList<Guid> excludeIds,
        int take,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether a payment comes too late: its purchase was closed unpaid, or the placement it was to buy has ended.
    /// Taking the money would sell nothing. No for a payment that is not for a purchase.
    /// <para>
    /// Nothing is loaded for it. The provider can take its time after this question, and whoever settles the payment
    /// has to read the rows as they are by then.
    /// </para>
    /// </summary>
    Task<bool> IsTooLateAsync(PaymentIntentId payment, CancellationToken cancellationToken = default);

    /// <summary>What still waits for its payment over any of these placements: their own purchase, or more days.</summary>
    Task<IReadOnlyList<MonetizationPurchase>> ListUnpaidAsync(
        IReadOnlyCollection<PlacementId> placements, CancellationToken cancellationToken = default);

    /// <summary>What was paid for over any of these placements: their own purchase, and more days.</summary>
    Task<IReadOnlyList<MonetizationPurchase>> ListPaidAsync(
        IReadOnlyCollection<PlacementId> placements, CancellationToken cancellationToken = default);

    /// <summary>
    /// Purchases that still wait for a payment that has failed, was called off or ran out, oldest first.
    /// Nothing closed a purchase with its payment before 24 Dec 2026.
    /// </summary>
    Task<IReadOnlyList<MonetizationPurchase>> ListAbandonedAsync(
        int take, CancellationToken cancellationToken = default);

    /// <summary>Whether this subject has ever bought this product. The one-time-only rule.</summary>
    Task<bool> HasCompletedPurchaseAsync(
        Guid buyerUserId,
        string productCode,
        SubjectReference subject,
        CancellationToken cancellationToken = default);
}
