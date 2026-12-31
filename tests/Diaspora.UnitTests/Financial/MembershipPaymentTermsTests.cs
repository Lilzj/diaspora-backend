using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Application.Memberships;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Extensibility.Memberships;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>What a payment for a membership has to be, and what becomes of one that is not (31 Dec 2026).</summary>
public sealed class MembershipPaymentTermsTests
{
    private static readonly DateTimeOffset Now = FinancialTestData.Now;
    private static readonly Guid Member = Guid.NewGuid();

    private readonly IMembershipSubjectAuthority _owner = Substitute.For<IMembershipSubjectAuthority>();
    private readonly IRefundRequestRepository _requests = Substitute.For<IRefundRequestRepository>();

    // ── What is due ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(2_500, "GBP", null)]
    [InlineData(2_499, "GBP", FinancialErrorCodes.MembershipAmountMismatch)]
    [InlineData(2_501, "GBP", FinancialErrorCodes.MembershipAmountMismatch)]
    [InlineData(2_500, "EUR", FinancialErrorCodes.MembershipAmountMismatch)]
    public void A_payment_is_what_is_due_to_the_penny_and_in_its_currency(long minorUnits, string currency, string? refused) =>
        Refusal(MembershipPaymentTerms.Check(Facts(), Member, Money.FromMinorUnits(minorUnits, currency)))
            .Should().Be(refused);

    [Fact]
    public void What_is_due_is_named_in_its_own_currency_when_another_was_offered() =>
        MembershipPaymentTerms.Check(
                Facts() with { Due = new MembershipAmountDue(3_000, "JPY", 0) }, Member, Money.FromMinorUnits(3_000, "GBP"))
            .Error.Description.Should().Contain("3000 JPY");

    [Fact]
    public void Nothing_is_paid_for_a_membership_that_is_somebody_elses_or_not_there()
    {
        var due = Money.FromMinorUnits(2_500, "GBP");

        var theirs = MembershipPaymentTerms.Check(Facts() with { MemberUserId = Guid.NewGuid() }, Member, due);

        Refusal(theirs).Should().Be(FinancialErrorCodes.MembershipNotFound);
        theirs.Error.Should().Be(MembershipPaymentTerms.Check(facts: null, Member, due).Error);
    }

    [Fact]
    public void Nothing_is_paid_for_a_membership_that_waits_for_no_payment_or_takes_none()
    {
        var due = Money.FromMinorUnits(2_500, "GBP");

        Refusal(MembershipPaymentTerms.Check(Facts() with { IsAwaitingPayment = false }, Member, due))
            .Should().Be(FinancialErrorCodes.MembershipPaymentAlreadyBound);
        Refusal(MembershipPaymentTerms.Check(Facts() with { Due = null }, Member, due))
            .Should().Be(FinancialErrorCodes.MembershipNotPayable);
    }

    [Fact]
    public async Task A_payment_for_something_else_is_nobodys_question()
    {
        var listing = SubjectReference.Create(MonetizationSubjectType.MarketplaceListing, Guid.NewGuid());
        var terms = new MembershipPaymentTerms(_owner);

        foreach (var subject in new[] { null, listing })
        {
            (await terms.CheckAsync(subject, Member, Money.FromMinorUnits(1, "GBP"), CancellationToken.None))
                .IsSuccess.Should().BeTrue();
        }

        await _owner.DidNotReceiveWithAnyArgs().DescribeAsync(default, default);
    }

    // ── Money that bought nothing ────────────────────────────────────────────────────────────

    /// <summary>Staff who have answered are not asked again. Whoever took their request back can be.</summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(RefundRequestStatus.Withdrawn, true)]
    [InlineData(RefundRequestStatus.Requested, false)]
    [InlineData(RefundRequestStatus.Approved, false)]
    [InlineData(RefundRequestStatus.Rejected, false)]
    public async Task Staff_are_asked_once_to_return_a_payment(RefundRequestStatus? before, bool isAsked)
    {
        var payment = Taken();
        AskedBefore(payment, before);

        (await Undelivered().AskForRefundAsync(payment, "It bought nothing.", CancellationToken.None))
            .Should().Be(isAsked);

        _requests.Received(isAsked ? 1 : 0).Add(Arg.Is<RefundRequest>(request =>
            request.PaymentIntentId == payment.Id
            && request.RequestedByUserId == payment.PayerUserId
            && request.AmountMinorUnits == 2_500
            && request.Reason == RefundReason.NotDelivered));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(RefundRequestStatus.Withdrawn, false)]
    [InlineData(RefundRequestStatus.Rejected, false)]
    [InlineData(RefundRequestStatus.Requested, true)]
    [InlineData(RefundRequestStatus.Approved, true)]
    public async Task A_payment_is_on_its_way_back_while_that_is_asked_or_agreed(RefundRequestStatus? before, bool isAsked)
    {
        var payment = Taken();
        AskedBefore(payment, before);

        (await Undelivered().IsAskedForAsync(payment.Id, CancellationToken.None)).Should().Be(isAsked);
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────────────────────

    private static MembershipSubjectFacts Facts() => new()
    {
        MemberUserId = Member,
        OrganizationId = Guid.NewGuid(),
        IsAwaitingPayment = true,
        Due = new MembershipAmountDue(2_500, "GBP", 2),
        LastActivatedAt = null
    };

    private static string? Refusal(Diaspora.SharedKernel.Results.Result result) =>
        result.IsSuccess ? null : result.Error.Code;

    private UndeliveredPayments Undelivered()
    {
        var guids = Substitute.For<IGuidGenerator>();
        guids.NewSequentialGuid().Returns(_ => Guid.NewGuid());

        return new UndeliveredPayments(
            _requests,
            new FinancialIntegrationEventRelay(
                Substitute.For<IIntegrationEventPublisher>(), NullLogger<FinancialIntegrationEventRelay>.Instance),
            guids,
            new FakeClock(Now));
    }

    private void AskedBefore(PaymentIntent payment, RefundRequestStatus? status)
    {
        RefundRequest? request = null;

        if (status is not null)
        {
            request = RefundRequest.Raise(
                RefundRequestId.New(), payment.Id, payment.PayerUserId, payment.Amount,
                RefundReason.RequestedByPayer, "Changed my mind.", Now);

            switch (status)
            {
                case RefundRequestStatus.Withdrawn:
                    request.Withdraw(Now);
                    break;
                case RefundRequestStatus.Approved:
                    request.Approve(Guid.NewGuid(), null, Now);
                    break;
                case RefundRequestStatus.Rejected:
                    request.Reject(Guid.NewGuid(), "It was used.", Now);
                    break;
            }
        }

        _requests.FindLatestAsync(payment.Id, Arg.Any<CancellationToken>()).Returns(request);
    }

    private static PaymentIntent Taken()
    {
        var payment = PaymentIntent.Create(
            PaymentIntentId.New(), Member, FinancialAccountId.New(), FinancialTestData.Gbp_(25m),
            PaymentMethodKind.Card, "Community membership", Now);
        payment.Submit(Guid.NewGuid(), Now);
        payment.Authorize(Guid.NewGuid(), GatewayReference.Create("simulated", "ref-1", "authorized"), Now);
        payment.Capture(payment.Amount, Now);

        return payment;
    }
}
