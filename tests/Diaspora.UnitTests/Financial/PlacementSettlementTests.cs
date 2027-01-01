using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.Promotions;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Financial.TestData;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>A payment and the end of the promotion it was for, at the same moment (24 Dec 2026).</summary>
public sealed class PlacementSettlementTests
{
    private static readonly DateTimeOffset Now = FinancialTestData.Now;

    /// <summary>
    /// The first thing that is read about the purchase is from before the promotion was called off, and the next from
    /// after it.
    /// </summary>
    [Fact]
    public async Task Money_that_arrives_while_a_promotion_is_called_off_waits_for_staff_to_return_it()
    {
        var payment = Taken();
        var purchase = PurchaseWith(payment);
        var isCalledOff = false;
        var purchases = Substitute.For<IMonetizationPurchaseRepository>();
        purchases.IsTooLateAsync(payment.Id, Arg.Any<CancellationToken>()).Returns(_ => IsCalledOffMeanwhile());
        purchases.FindByPaymentIntentAsync(payment.Id, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (IsCalledOffMeanwhile())
            {
                purchase.Cancel(Now);
            }

            return purchase;
        });

        var payments = Substitute.For<IPaymentIntentRepository>();
        payments.FindAsync(payment.Id, Arg.Any<CancellationToken>()).Returns(payment);
        var requests = Substitute.For<IRefundRequestRepository>();
        requests.FindLatestAsync(payment.Id, Arg.Any<CancellationToken>()).Returns((RefundRequest?)null);

        await Settlement(purchases, payments, requests).PaidAsync(payment.Id, transaction: null, CancellationToken.None);

        requests.Received(1).Add(Arg.Is<RefundRequest>(request => request.PaymentIntentId == payment.Id));

        bool IsCalledOffMeanwhile()
        {
            var before = isCalledOff;
            isCalledOff = true;

            return before;
        }
    }

    private static PlacementSettlement Settlement(
        IMonetizationPurchaseRepository purchases,
        IPaymentIntentRepository payments,
        IRefundRequestRepository requests)
    {
        var guids = Substitute.For<IGuidGenerator>();
        guids.NewSequentialGuid().Returns(_ => Guid.NewGuid());

        return new PlacementSettlement(
            purchases,
            Substitute.For<IPlacementRepository>(),
            Substitute.For<IPlacementSchedule>(),
            Substitute.For<IPlacementFacts>(),
            payments,
            new UndeliveredPayments(
                requests,
                new FinancialIntegrationEventRelay(
                    Substitute.For<IIntegrationEventPublisher>(), NullLogger<FinancialIntegrationEventRelay>.Instance),
                guids,
                new FakeClock(Now)),
            new DiscountCodes(
                Substitute.For<IPromotionRepository>(),
                Substitute.For<IPromotionRedemptionRepository>(),
                guids,
                new FakeClock(Now)),
            new FakeClock(Now));
    }

    private static PaymentIntent Taken()
    {
        var payment = PaymentIntent.Create(
            PaymentIntentId.New(), Guid.NewGuid(), FinancialAccountId.New(), FinancialTestData.Gbp_(25m),
            PaymentMethodKind.Card, "A week higher up in search", Now);
        payment.Submit(Guid.NewGuid(), Now);
        payment.Authorize(Guid.NewGuid(), GatewayReference.Create("simulated", "ref-1", "authorized"), Now);
        payment.Capture(payment.Amount, Now);

        return payment;
    }

    private static MonetizationPurchase PurchaseWith(PaymentIntent payment)
    {
        var purchase = MonetizationPurchase.Record(
            MonetizationPurchaseId.New(), payment.PayerUserId, payment.AccountId, MonetizationProductId.New(),
            "marketplace.listing.boost.7d", MonetizationProductCategory.BoostedListing,
            SubjectReference.Create(MonetizationSubjectType.MarketplaceListing, Guid.NewGuid()),
            payment.Amount, payment.Amount, Now);
        purchase.AttachPayment(payment.Id);
        purchase.AttachPlacement(PlacementId.New());

        return purchase;
    }
}
