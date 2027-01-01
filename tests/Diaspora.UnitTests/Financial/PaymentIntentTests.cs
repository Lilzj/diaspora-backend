using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Events;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// The payment lifecycle.
/// <para>
/// The refusals are the point. A payment that quietly went backwards is the defect nobody finds
/// until a reconciliation two months later.
/// </para>
/// </summary>
public class PaymentIntentTests
{
    [Fact]
    public void A_new_intent_is_a_draft_and_announces_itself()
    {
        var intent = Intent();

        intent.Status.Should().Be(PaymentIntentStatus.Draft);
        intent.DomainEvents.Should().ContainSingle();
    }

    [Fact]
    public void A_payment_for_nothing_is_refused()
    {
        var create = () => Intent(0m);

        create.Should().Throw<DomainException>().WithMessage("*Grant credit instead*");
    }

    [Fact]
    public void The_lifecycle_runs_draft_to_pending_to_authorized_to_captured_to_settled()
    {
        var intent = Intent();

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Status.Should().Be(PaymentIntentStatus.Pending);

        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);
        intent.Status.Should().Be(PaymentIntentStatus.Authorized);

        intent.Capture(intent.Amount, FinancialTestData.Now);
        intent.Status.Should().Be(PaymentIntentStatus.Captured);

        intent.Settle(FinancialTestData.Now, "settled");
        intent.Status.Should().Be(PaymentIntentStatus.Settled);
    }

    // ── To another member (1 Jan 2027) ───────────────────────────────────

    [Fact]
    public void A_direct_payment_knows_whom_it_goes_to()
    {
        var payee = Payee();
        var intent = Direct(payee);

        intent.Payee.Should().Be(payee);
        intent.WentTo(payee.OwnerId).Should().BeTrue();
        intent.WentTo(intent.PayerUserId).Should().BeFalse();
        intent.IsBetween(payee.OwnerId).Should().BeTrue();
        intent.IsBetween(intent.PayerUserId).Should().BeTrue();
        intent.IsBetween(Guid.NewGuid()).Should().BeFalse();
    }

    /// <summary>An organisation's identifier is not a member's, whatever it happens to be.</summary>
    [Fact]
    public void Money_that_went_to_an_organisation_went_to_no_member()
    {
        var organisation = Payee() with { OwnerType = FinancialAccountType.Organization };

        Direct(organisation).WentTo(organisation.OwnerId).Should().BeFalse();
    }

    [Theory]
    [InlineData(PaymentPurpose.DirectPayment, false)]
    [InlineData(PaymentPurpose.Purchase, true)]
    [InlineData(PaymentPurpose.Deposit, true)]
    public void Only_a_direct_payment_goes_to_somebody(PaymentPurpose purpose, bool toSomebody)
    {
        var create = () => Direct(toSomebody ? Payee() : null, purpose);

        create.Should().Throw<DomainException>()
            .Which.Code.Should().Be(FinancialErrorCodes.DirectPaymentPayeeInvalid);
    }

    [Fact]
    public void Nobody_pays_themselves()
    {
        var account = FinancialAccountId.From(Guid.NewGuid());
        var create = () => Direct(Payee() with { AccountId = account }, account: account);

        create.Should().Throw<DomainException>().WithMessage("Nobody pays themselves.");
    }

    [Fact]
    public void Taking_the_money_tells_who_got_it_and_for_what()
    {
        var payee = Payee();
        var intent = Direct(payee);
        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);

        intent.Capture(intent.Amount, FinancialTestData.Now);

        var told = intent.DomainEvents.OfType<PaymentCapturedDomainEvent>().Single();
        told.Payee.Should().Be(payee);
        told.Description.Should().Be("Bicycle");
    }

    private static PaymentPayee Payee() =>
        new(FinancialAccountId.From(Guid.NewGuid()), Guid.NewGuid(), FinancialAccountType.Personal);

    private static PaymentIntent Direct(
        PaymentPayee? payee,
        PaymentPurpose purpose = PaymentPurpose.DirectPayment,
        FinancialAccountId? account = null) =>
        PaymentIntent.Create(
            PaymentIntentId.From(Guid.NewGuid()),
            Guid.NewGuid(),
            account ?? FinancialAccountId.From(Guid.NewGuid()),
            Money.FromAmount(25m, "GBP"),
            PaymentMethodKind.Wallet,
            "Bicycle",
            FinancialTestData.Now,
            purpose: purpose,
            payee: payee);

    /// <summary>
    /// Several real methods have no separate authorisation step at all: a bank transfer and a
    /// mobile-money push either happened or did not.
    /// </summary>
    [Fact]
    public void A_capture_is_permitted_straight_from_pending()
    {
        var intent = Intent();

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Capture(intent.Amount, FinancialTestData.Now);

        intent.Status.Should().Be(PaymentIntentStatus.Captured);
    }

    [Fact]
    public void A_capture_larger_than_the_authorised_amount_is_refused()
    {
        var intent = Intent(25m);

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);

        var capture = () => intent.Capture(FinancialTestData.Gbp_(26m), FinancialTestData.Now);

        capture.Should().Throw<DomainException>().WithMessage("*cannot exceed*");
    }

    /// <summary>A partial fulfilment is legitimate and common.</summary>
    [Fact]
    public void A_capture_smaller_than_the_authorised_amount_is_allowed()
    {
        var intent = Intent(25m);

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);
        intent.Capture(FinancialTestData.Gbp_(10m), FinancialTestData.Now);

        intent.CapturedMinorUnits.Should().Be(1000);
        intent.RefundableRemaining.MinorUnits.Should().Be(1000);
    }

    [Fact]
    public void A_capture_in_another_currency_is_refused()
    {
        var intent = Intent();

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);

        var capture = () => intent.Capture(
            Money.FromAmount(25m, "USD"), FinancialTestData.Now);

        capture.Should().Throw<DomainException>().WithMessage("*cannot settle*");
    }

    /// <summary>
    /// Cancelling a captured payment is a refund, and one method meaning both would give the
    /// platform two names for an operation whose accounting is entirely different.
    /// </summary>
    [Fact]
    public void A_captured_payment_cannot_be_cancelled()
    {
        var intent = Captured();

        var cancel = () => intent.Cancel(FinancialTestData.Now);

        cancel.Should().Throw<DomainException>().WithMessage("*Refund it*");
    }

    [Fact]
    public void An_uncaptured_payment_cannot_be_refunded()
    {
        var intent = Intent();

        var refund = () => intent.Refund(
            Guid.NewGuid(), intent.Amount, RefundReason.RequestedByPayer, FinancialTestData.Now);

        refund.Should().Throw<DomainException>().WithMessage("*Only a captured payment*");
    }

    [Fact]
    public void A_partial_refund_leaves_the_intent_captured()
    {
        var intent = Captured(25m);

        intent.Refund(
            Guid.NewGuid(),
            FinancialTestData.Gbp_(10m),
            RefundReason.RequestedByPayer,
            FinancialTestData.Now);

        intent.Status.Should().Be(PaymentIntentStatus.Captured);
        intent.RefundedMinorUnits.Should().Be(1000);
        intent.RefundableRemaining.MinorUnits.Should().Be(1500);
    }

    [Fact]
    public void A_full_refund_moves_the_intent_to_refunded()
    {
        var intent = Captured(25m);

        intent.Refund(
            Guid.NewGuid(), intent.Amount, RefundReason.Duplicate, FinancialTestData.Now);

        intent.Status.Should().Be(PaymentIntentStatus.Refunded);
        intent.RefundableRemaining.IsZero.Should().BeTrue();
    }

    [Fact]
    public void Refunding_more_than_was_captured_is_refused()
    {
        var intent = Captured(25m);

        var refund = () => intent.Refund(
            Guid.NewGuid(),
            FinancialTestData.Gbp_(26m),
            RefundReason.Goodwill,
            FinancialTestData.Now);

        refund.Should().Throw<DomainException>().WithMessage("*larger than what remains*");
    }

    // ── A refund its provider has not answered ───────────────────────────────────────────────

    /// <summary>No money has moved for certain, and what may be on its way is not left either.</summary>
    [Fact]
    public void A_refund_that_waits_for_its_provider_is_not_counted_and_not_left()
    {
        var intent = Captured(25m);
        intent.ClearDomainEvents();

        var refund = Begin(intent, 10m);

        refund.Status.Should().Be(RefundStatus.Pending);
        intent.RefundUnderWay.Should().BeSameAs(refund);
        intent.RefundedMinorUnits.Should().Be(0);
        intent.RefundableRemaining.MinorUnits.Should().Be(1500);
        intent.DomainEvents.Should().BeEmpty("nobody is told of money that may not have moved");
    }

    [Fact]
    public void A_refund_its_provider_made_is_counted_and_told_once()
    {
        var intent = Captured(25m);
        intent.ClearDomainEvents();
        var refund = Begin(intent, 25m);

        intent.CompleteRefund(refund.RefundId, FinancialTestData.Now.AddMinutes(1), " re_1 ");

        refund.Status.Should().Be(RefundStatus.Succeeded);
        refund.ExternalReference.Should().Be("re_1");
        intent.RefundUnderWay.Should().BeNull();
        intent.Status.Should().Be(PaymentIntentStatus.Refunded);
        intent.DomainEvents.OfType<RefundIssuedDomainEvent>().Should().ContainSingle()
            .Which.Should().Match<RefundIssuedDomainEvent>(told =>
                told.AmountMinorUnits == 2500 && told.IsFullRefund && told.RefundId.Value == refund.RefundId);

        var twice = () => intent.CompleteRefund(refund.RefundId, FinancialTestData.Now);

        twice.Should().Throw<DomainException>().WithMessage("*answered already*");
        intent.RefundedMinorUnits.Should().Be(2500);
    }

    [Fact]
    public void A_refund_its_provider_refused_leaves_the_money_to_be_refunded()
    {
        var intent = Captured(25m);
        var refund = Begin(intent, 25m);

        intent.FailRefund(refund.RefundId, FinancialTestData.Now);

        refund.Status.Should().Be(RefundStatus.Failed);
        intent.RefundableRemaining.MinorUnits.Should().Be(2500);
        Begin(intent, 25m).RefundId.Should().NotBe(refund.RefundId);
    }

    [Fact]
    public void Another_refund_waits_until_the_first_is_answered()
    {
        var intent = Captured(25m);
        Begin(intent, 10m);

        var second = () => Begin(intent, 5m);

        second.Should().Throw<DomainException>().WithMessage("*refund of 10.00 GBP*")
            .Which.Code.Should().Be(FinancialErrorCodes.RefundUnderWay);
        intent.Refunds.Should().ContainSingle();
    }

    /// <summary>What a provider has done is done, whatever else is waiting.</summary>
    [Fact]
    public void Money_the_provider_has_given_back_is_counted_beside_a_refund_that_waits()
    {
        var intent = Captured(25m);
        Begin(intent, 10m);

        intent.Refund(
            Guid.NewGuid(), FinancialTestData.Gbp_(20m), RefundReason.RequestedByPayer, FinancialTestData.Now);

        intent.RefundedMinorUnits.Should().Be(2000);
        intent.RefundableRemaining.IsZero.Should().BeTrue();
        intent.RefundUnderWay.Should().NotBeNull();
    }

    private static RefundRecord Begin(PaymentIntent intent, decimal amount) =>
        intent.BeginRefund(
            Guid.NewGuid(), FinancialTestData.Gbp_(amount), RefundReason.Goodwill, FinancialTestData.Now);

    /// <summary>
    /// Three declines followed by a success is a different story from one clean success, and it is
    /// the story a fraud model, a support agent and a retry policy all need.
    /// </summary>
    [Fact]
    public void Every_attempt_is_kept_including_the_failures()
    {
        var intent = Intent();

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now, "simulated");
        intent.Fail(Guid.NewGuid(), "card_declined", "Declined.", false, FinancialTestData.Now);

        intent.Attempts.Should().HaveCount(2);
        intent.Attempts[^1].Status.Should().Be(PaymentAttemptStatus.Failed);
        intent.Attempts[^1].FailureCode.Should().Be("card_declined");
    }

    /// <summary>
    /// Another try is another payment, so the payer hears of each one. Their notice has the platform's hour for
    /// its window because of this: one payment never has a second failure for it to hold back.
    /// </summary>
    [Fact]
    public void A_payment_fails_once()
    {
        var intent = Intent();

        intent.Fail(Guid.NewGuid(), "card_declined", "Declined.", true, FinancialTestData.Now);
        intent.Fail(Guid.NewGuid(), "expired_card", "Expired.", true, FinancialTestData.Now.AddMinutes(1));

        intent.DomainEvents.OfType<PaymentFailedDomainEvent>().Should().ContainSingle()
            .Which.FailureCode.Should().Be("card_declined");
    }

    [Fact]
    public void A_challenge_keeps_the_intent_pending_and_carries_the_payload()
    {
        var intent = Intent();

        intent.RequireAction(Guid.NewGuid(), "challenge-token", FinancialTestData.Now);

        intent.Status.Should().Be(PaymentIntentStatus.Pending);
        intent.NextActionPayload.Should().Be("challenge-token");
    }

    [Fact]
    public void An_authorisation_clears_a_pending_challenge()
    {
        var intent = Intent();

        intent.RequireAction(Guid.NewGuid(), "challenge-token", FinancialTestData.Now);
        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);

        intent.NextActionPayload.Should().BeNull();
    }

    [Fact]
    public void An_intent_past_its_expiry_reports_that_it_has_lapsed()
    {
        var intent = Intent();

        intent.HasExpired(FinancialTestData.Now).Should().BeFalse();
        intent.HasExpired(FinancialTestData.Now.AddDays(8)).Should().BeTrue();
    }

    // ── Money that comes at another time than expected ───────────────────────────────────────

    /// <summary>Somebody can pay on a page that was still open. The money is there then, and can be given back.</summary>
    [Theory]
    [InlineData(PaymentIntentStatus.Failed)]
    [InlineData(PaymentIntentStatus.Cancelled)]
    [InlineData(PaymentIntentStatus.Expired)]
    public void Money_that_came_after_the_end_is_written_down(PaymentIntentStatus ended)
    {
        var intent = Ended(ended);
        intent.EndedUnpaid.Should().BeTrue();

        intent.ConfirmCapture(intent.Amount, FinancialTestData.Now, GatewayReference.Create("simulated", "hold"));

        intent.Status.Should().Be(PaymentIntentStatus.Captured);
        intent.EndedUnpaid.Should().BeFalse();
        intent.RefundableRemaining.Should().Be(intent.Amount);
        intent.GatewayExternalReference.Should().Be("hold");
        (intent.TerminatedAt, intent.FailureCode, intent.FailureMessage).Should().Be((null, null, null));
        intent.DomainEvents.OfType<PaymentCapturedDomainEvent>().Should().ContainSingle()
            .Which.EndedBefore.Should().BeTrue();
    }

    [Theory]
    [InlineData(PaymentIntentStatus.Failed)]
    [InlineData(PaymentIntentStatus.Cancelled)]
    [InlineData(PaymentIntentStatus.Expired)]
    public void Nobody_takes_money_for_a_payment_that_has_ended(PaymentIntentStatus ended)
    {
        var intent = Ended(ended);

        var take = () => intent.Capture(intent.Amount, FinancialTestData.Now);

        take.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentTransitionInvalid);
    }

    [Fact]
    public void A_payment_that_was_waiting_says_that_it_had_not_ended()
    {
        var intent = Intent();
        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);

        intent.ConfirmCapture(intent.Amount, FinancialTestData.Now);

        intent.DomainEvents.OfType<PaymentCapturedDomainEvent>().Should().ContainSingle()
            .Which.EndedBefore.Should().BeFalse();
    }

    [Fact]
    public void Money_is_written_down_once()
    {
        var intent = Captured(25m);

        var again = () => intent.ConfirmCapture(intent.Amount, FinancialTestData.Now);

        again.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentTransitionInvalid);

        intent.Refund(Guid.NewGuid(), intent.Amount, RefundReason.Goodwill, FinancialTestData.Now);

        intent.EndedUnpaid.Should().BeFalse();
        again.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentTransitionInvalid);
    }

    [Fact]
    public void More_than_was_asked_for_is_not_written_down_after_the_end_either()
    {
        var intent = Ended(PaymentIntentStatus.Cancelled);

        var tooMuch = () => intent.ConfirmCapture(FinancialTestData.Gbp_(26m), FinancialTestData.Now);

        tooMuch.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentCaptureFailed);
        intent.Status.Should().Be(PaymentIntentStatus.Cancelled);
        intent.TerminatedAt.Should().NotBeNull();
    }

    /// <summary>A card can be declined before another one pays, and the news of the first can come last.</summary>
    [Fact]
    public void A_payment_that_was_made_does_not_fail_afterwards()
    {
        var intent = Captured(25m);

        var fail = () => intent.Fail(Guid.NewGuid(), "card_declined", "Declined.", false, FinancialTestData.Now);

        fail.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentTransitionInvalid);

        intent.Settle(FinancialTestData.Now);

        fail.Should().Throw<DomainException>().Which.Code.Should().Be(FinancialErrorCodes.PaymentTransitionInvalid);
    }

    [Fact]
    public void A_payment_waits_on_the_page_it_was_opened_on_last()
    {
        var intent = Intent();
        intent.WaitsOn("first").Should().BeFalse();

        intent.RequireAction(Guid.NewGuid(), "https://pay.example/first", FinancialTestData.Now, "simulated", "first");
        intent.WaitsOn("first").Should().BeTrue();

        intent.RequireAction(Guid.NewGuid(), "https://pay.example/second", FinancialTestData.Now, "simulated", "second");
        (intent.WaitsOn("first"), intent.WaitsOn("second")).Should().Be((false, true));
        intent.Attempts.Select(attempt => attempt.ExternalReference).Should().Equal("first", "second");

        intent.Cancel(FinancialTestData.Now);
        intent.WaitsOn("second").Should().BeFalse();
    }

    private static PaymentIntent Ended(PaymentIntentStatus how)
    {
        var intent = Intent();

        if (how == PaymentIntentStatus.Failed)
        {
            intent.Fail(Guid.NewGuid(), "card_declined", "Declined.", false, FinancialTestData.Now);
        }
        else
        {
            intent.Cancel(FinancialTestData.Now, expired: how == PaymentIntentStatus.Expired);
        }

        intent.Status.Should().Be(how);

        return intent;
    }

    [Fact]
    public void A_cancelled_intent_stays_cancelled()
    {
        var intent = Intent();

        intent.Cancel(FinancialTestData.Now);
        intent.Cancel(FinancialTestData.Now, expired: true);

        intent.Status.Should().Be(PaymentIntentStatus.Cancelled);
    }

    private static PaymentIntent Intent(decimal amount = 25m) =>
        PaymentIntent.Create(
            PaymentIntentId.New(),
            Guid.NewGuid(),
            FinancialAccountId.New(),
            FinancialTestData.Gbp_(amount),
            PaymentMethodKind.Card,
            "A test payment",
            FinancialTestData.Now);

    private static PaymentIntent Captured(decimal amount = 25m)
    {
        var intent = Intent(amount);

        intent.Submit(Guid.NewGuid(), FinancialTestData.Now);
        intent.Authorize(Guid.NewGuid(), Gateway(), FinancialTestData.Now);
        intent.Capture(intent.Amount, FinancialTestData.Now);

        return intent;
    }

    private static GatewayReference Gateway() =>
        GatewayReference.Create("simulated", "sim_ref_1", "succeeded");
}
