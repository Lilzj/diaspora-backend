using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;

namespace Diaspora.Modules.Financial.Domain.Payments;

/// <summary>Retrieval and staging for member refund requests.</summary>
public interface IRefundRequestRepository
{
    void Add(RefundRequest request);

    void Update(RefundRequest request);

    Task<RefundRequest?> FindAsync(
        RefundRequestId requestId, CancellationToken cancellationToken = default);

    /// <summary>The open request for a payment, or null. At most one exists.</summary>
    Task<RefundRequest?> FindOpenAsync(
        PaymentIntentId paymentIntentId, CancellationToken cancellationToken = default);

    /// <summary>The last request for a payment, whatever became of it, or null when there was none.</summary>
    Task<RefundRequest?> FindLatestAsync(
        PaymentIntentId paymentIntentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RefundRequest>> ListForUserAsync(
        Guid userId, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// The member's requests that still owe them something: waiting for an answer, or agreed with no
    /// refund issued yet (21 Dec 2026). Every one, unpaged, because each is money the member's
    /// account must not be deleted before.
    /// </summary>
    Task<IReadOnlyList<RefundRequest>> ListUnsettledForUserAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests for money that went to this member or organization, which nobody has answered. Every one, unpaged, like
    /// <see cref="ListUnsettledForUserAsync"/>.
    /// </summary>
    Task<IReadOnlyList<RefundRequest>> ListOpenAgainstAsync(
        Guid payeeId, FinancialAccountType payeeType, CancellationToken cancellationToken = default);

    /// <summary>The last request for each of these payments that has one.</summary>
    Task<IReadOnlyDictionary<Guid, RefundRequest>> FindLatestAsync(
        IReadOnlyCollection<PaymentIntentId> paymentIntentIds, CancellationToken cancellationToken = default);

    /// <summary>Everything waiting for somebody to answer, oldest first. The staff queue.</summary>
    Task<IReadOnlyList<RefundRequest>> ListByStatusAsync(
        RefundRequestStatus status, int take, CancellationToken cancellationToken = default);
}
