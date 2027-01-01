using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Services;

/// <summary>
/// Puts money that bought nothing before staff.
/// <para><b>Nothing here gives money back.</b> Staff decide about it, as they do when the member asks.</para>
/// <para>Whoever calls saves.</para>
/// </summary>
public sealed class UndeliveredPayments
{
    private readonly IRefundRequestRepository _requests;
    private readonly FinancialIntegrationEventRelay _relay;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public UndeliveredPayments(
        IRefundRequestRepository requests,
        FinancialIntegrationEventRelay relay,
        IGuidGenerator guids,
        IClock clock)
    {
        _requests = requests;
        _relay = relay;
        _guids = guids;
        _clock = clock;
    }

    /// <summary>Whether the money is going back already, or somebody has asked for that and has no answer yet.</summary>
    public async Task<bool> IsAskedForAsync(PaymentIntentId payment, CancellationToken cancellationToken) =>
        await _requests.FindLatestAsync(payment, cancellationToken)
            is { Status: RefundRequestStatus.Requested or RefundRequestStatus.Approved };

    /// <summary>
    /// Asks staff to return what is left of a payment. Not when they have been asked about it before, whatever they
    /// answered: only the payer taking a request back leaves it open to be asked again.
    /// </summary>
    /// <param name="why">What the payment did not buy, for staff and for the payer.</param>
    /// <returns>Whether they were asked now.</returns>
    public async Task<bool> AskForRefundAsync(PaymentIntent taken, string why, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(taken);

        if (taken.RefundableRemaining.IsZero
            || await _requests.FindLatestAsync(taken.Id, cancellationToken)
                is { Status: not RefundRequestStatus.Withdrawn })
        {
            return false;
        }

        var request = RefundRequest.Raise(
            RefundRequestId.From(_guids.NewSequentialGuid()),
            taken.Id,
            taken.PayerUserId,
            taken.RefundableRemaining,
            RefundReason.NotDelivered,
            $"Raised by the platform. {why}",
            _clock.UtcNow);

        _requests.Add(request);

        await _relay.PublishAsync(request, isDecision: false, cancellationToken: cancellationToken);

        return true;
    }
}
