using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.EventHandlers;
using Diaspora.Modules.Financial.Application.Memberships;
using Diaspora.Modules.Financial.Application.Rewards;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Application.Webhooks;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.Rewards;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Webhooks;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Modules.Financial.Extensibility.Gateways;
using Diaspora.Modules.Financial.Extensibility.Memberships;
using Diaspora.Modules.Financial.Extensibility.Payouts;
using Diaspora.Modules.Financial.Extensibility.Provisioning;
using Diaspora.Modules.Financial.Options;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// Money after its owner has gone — 22 Dec 2026, PR 6. Nothing opens an account for them again, whoever asks, and a
/// refund that has nowhere to go stops before a provider is told to send it.
/// </summary>
public sealed class ClosedAccountTests
{
    private static readonly DateTimeOffset Now = FinancialTestData.Now;

    private readonly IFinancialAccountRepository _accounts = Substitute.For<IFinancialAccountRepository>();
    private readonly IWalletRepository _wallets = Substitute.For<IWalletRepository>();
    private readonly IRewardAccountRepository _points = Substitute.For<IRewardAccountRepository>();

    // ── Accounts ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_member_who_had_no_account_when_they_were_erased_gets_none_afterwards()
    {
        var member = Guid.NewGuid();
        var identities = Identities(new FakeErasedMembers(member));

        (await identities.TryGetOrCreateAsync(member, FinancialAccountType.Personal, "GBP")).Should().BeNull();

        var refusal = await identities
            .Invoking(service => service.GetOrCreateAsync(member, FinancialAccountType.Personal, "GBP"))
            .Should().ThrowAsync<DomainException>();
        refusal.Which.Code.Should().Be("financial.account.closed");
        refusal.Which.Message.Should().Be(
            "That account is closed, so money can no longer move in or out of it.");

        _accounts.DidNotReceiveWithAnyArgs().Add(default!);
        _wallets.DidNotReceiveWithAnyArgs().Add(default!);
    }

    /// <summary>The closed account is the record that lasts, so nobody else has to be asked about it.</summary>
    [Fact]
    public async Task A_closed_account_is_answered_for_without_asking_who_was_erased()
    {
        var account = FinancialTestData.Account();
        account.Close(Now);
        Holds(account);
        var erased = new FakeErasedMembers();

        (await Identities(erased).TryGetOrCreateAsync(account.OwnerId, FinancialAccountType.Personal, "USD"))
            .Should().BeNull();

        erased.Asked.Should().Be(0);
        _wallets.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task A_closed_account_is_not_given_a_wallet_in_a_new_currency()
    {
        var account = FinancialTestData.Account();
        account.Close(Now);

        (await Identities(new FakeErasedMembers()).EnsureWalletsAsync(account, "USD")).Should().BeEmpty();
        (await Identities(new FakeErasedMembers()).PrimaryWalletAsync(account, "USD")).Should().BeNull();

        _wallets.DidNotReceiveWithAnyArgs().Add(default!);
    }

    [Fact]
    public async Task Everybody_else_still_gets_an_account_the_first_time_one_is_needed()
    {
        var member = Guid.NewGuid();

        var account = await Identities(new FakeErasedMembers(Guid.NewGuid()))
            .GetOrCreateAsync(member, FinancialAccountType.Personal, "GBP");

        account.OwnerId.Should().Be(member);
        _accounts.Received(1).Add(account);
    }

    /// <summary>An organisation is not a member. Whoever opened its account leaving changes nothing about it.</summary>
    [Fact]
    public async Task An_organisations_account_is_opened_without_asking_about_members()
    {
        var erased = new FakeErasedMembers();

        await Identities(erased).GetOrCreateAsync(Guid.NewGuid(), FinancialAccountType.Organization, "GBP");

        erased.Asked.Should().Be(0);
    }

    // ── Points ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task No_points_account_is_opened_for_an_erased_member_and_one_is_for_anybody_else()
    {
        var gone = Guid.NewGuid();
        var member = Guid.NewGuid();
        var opener = new RewardAccountOpener(_points, new FakeErasedMembers(gone), Guids(), Clock());

        (await opener.OpenAsync(gone)).Should().BeNull();
        _points.DidNotReceiveWithAnyArgs().Add(default!);

        var opened = await opener.OpenAsync(member);
        opened!.MemberUserId.Should().Be(member);
        _points.Received(1).Add(opened);
    }

    // ── Refunds ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A purchase paid from a wallet goes back into it. Once its owner is erased that wallet is closed and the refund
    /// cannot land: the answer says so, and the provider is never asked.
    /// </summary>
    [Fact]
    public async Task A_refund_to_a_closed_wallet_is_refused_before_the_provider_is_asked()
    {
        var closed = FinancialTestData.Wallet_();
        closed.Close(Now, "The account was deleted.");
        Primary(closed);
        Platform(WalletType.Revenue, Funded(10_000));

        await ShouldBeRefusedAsync(
            Taken(PaymentMethodKind.Wallet, PaymentPurpose.Purchase),
            "financial.wallet.closed",
            "The wallet behind this payment is closed, so nothing was refunded. "
            + "A member's wallet is closed when their account is deleted.");
    }

    [Fact]
    public async Task A_deposit_cannot_be_refunded_out_of_a_closed_wallet_and_the_provider_is_not_asked()
    {
        var closed = FinancialTestData.Wallet_();
        closed.Close(Now, "The account was deleted.");
        Primary(closed);
        Platform(WalletType.Clearing, FinancialTestData.ClearingWallet());

        await ShouldBeRefusedAsync(
            Taken(PaymentMethodKind.Card, PaymentPurpose.Deposit),
            "financial.wallet.closed",
            "The wallet behind this payment is closed, so nothing was refunded. "
            + "A member's wallet is closed when their account is deleted.");
    }

    [Fact]
    public async Task A_deposit_already_spent_or_frozen_says_which_and_the_provider_is_not_asked()
    {
        Platform(WalletType.Clearing, FinancialTestData.ClearingWallet());
        Primary(Funded(100));

        await ShouldBeRefusedAsync(
            Taken(PaymentMethodKind.Card, PaymentPurpose.Deposit),
            "financial.wallet.insufficient_funds",
            "The wallet this payment went into no longer holds enough, so nothing was refunded.");

        var frozen = Funded(10_000);
        frozen.Freeze("Under review.", Now);
        Primary(frozen);

        await ShouldBeRefusedAsync(
            Taken(PaymentMethodKind.Card, PaymentPurpose.Deposit),
            "financial.wallet.frozen",
            "The wallet this payment went into is frozen, so nothing was refunded.");
    }

    // ── Payouts ──────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A payout can come back months after it was made. The money has nowhere to go and staff settle it, and what the
    /// provider says about it is kept. The address it quotes is not, once the account it belonged to is erased.
    /// </summary>
    [Theory]
    [InlineData(true, "account is unclaimed.", "Paypal account")]
    [InlineData(false, "ama.mensah@example.com is unclaimed.", "Paypal ama.mensah@example.com")]
    public async Task A_payout_that_comes_back_says_whose_it_was_only_while_they_are_here(
        bool gone, string words, string label)
    {
        var member = Guid.NewGuid();
        var payout = Paid(member, "Paypal ama.mensah@example.com");
        var erased = new FakeErasedMembers();

        if (gone)
        {
            erased.Erase(member);
            payout.ForgetDestination(Now);
        }

        Platform(WalletType.Clearing, FinancialTestData.ClearingWallet());

        var answer = await Payouts(payout, erased).Handle(
            new ProcessPayoutWebhookCommand
            {
                Provider = "paypal",
                RawBody = "{}",
                Headers = new Dictionary<string, string>()
            },
            CancellationToken.None);

        answer.Value.Outcome.Should().Be(nameof(WebhookOutcome.Applied));
        payout.Status.Should().Be(WithdrawalStatus.Reversed);
        payout.FailureCode.Should().Be("UNCLAIMED");
        payout.FailureMessage.Should().Be(words);
        payout.DestinationLabel.Should().Be(label);
    }

    /// <summary>PayPal says that this one came back, and the wallet it came from is closed.</summary>
    private ProcessPayoutWebhookCommandHandler Payouts(Withdrawal payout, FakeErasedMembers erased)
    {
        var processor = Substitute.For<IPayoutWebhookProcessor>();
        processor.Provider.Returns("paypal");
        processor.ProcessAsync(Arg.Any<PayoutWebhookEnvelope>(), Arg.Any<CancellationToken>()).Returns(
            new PayoutWebhookResult
            {
                IsVerified = true,
                IsRecognized = true,
                EventId = "WH-1",
                EventKind = "reversed",
                WithdrawalReference = payout.Id.Value.ToString("N"),
                FailureCode = "UNCLAIMED",
                FailureMessage = "ama.mensah@example.com is unclaimed."
            });

        var withdrawals = Substitute.For<IWithdrawalRepository>();
        withdrawals.FindAsync(payout.Id, Arg.Any<CancellationToken>()).Returns(payout);

        var ledger = Substitute.For<ILedgerPostingService>();
        ledger.PostAsync(Arg.Any<LedgerPostingRequest>(), Arg.Any<CancellationToken>()).Returns(
            Result.Failure<LedgerPostingResult>(Error.Conflict("financial.wallet.closed", "The wallet is closed.")));

        return new ProcessPayoutWebhookCommandHandler(
            [processor],
            Substitute.For<IProcessedWebhookEventRepository>(),
            withdrawals,
            new WithdrawalProcessor(ledger, Identities(erased)),
            new FinancialIntegrationEventRelay(
                Substitute.For<IIntegrationEventPublisher>(), NullLogger<FinancialIntegrationEventRelay>.Instance),
            erased,
            Substitute.For<IUnitOfWork>(),
            Guids(),
            Clock(),
            NullLogger<ProcessPayoutWebhookCommandHandler>.Instance);
    }

    private static Withdrawal Paid(Guid member, string label)
    {
        var payout = Withdrawal.Request(
            WithdrawalId.New(), member, FinancialAccountId.New(), WalletId.New(), PayoutDestinationId.New(), label,
            Money.FromMinorUnits(10_000, "GBP"), Money.FromMinorUnits(250, "GBP"), Now);
        payout.MarkCompleted(Now, "ITEM-1");

        return payout;
    }

    private async Task ShouldBeRefusedAsync(PaymentIntent payment, string code, string message)
    {
        var gateway = Substitute.For<IPaymentGateway>();
        var gateways = Substitute.For<IPaymentGatewayRegistry>();
        gateways.Find(Arg.Any<string>()).Returns(gateway);
        var ledger = Substitute.For<ILedgerPostingService>();

        var refunded = await new PaymentProcessor(
                gateways, ledger, Identities(new FakeErasedMembers()), Substitute.For<IPaymentIntentRepository>(),
                Substitute.For<IMonetizationPurchaseRepository>(),
                new MembershipPaymentTerms(Substitute.For<IMembershipSubjectAuthority>()), Guids(), Clock(),
                NullLogger<PaymentProcessor>.Instance)
            .BeginRefundAsync(
                payment, payment.Amount, RefundReason.RequestedByPayer, Guid.NewGuid(), "Asked for it back.");

        refunded.IsFailure.Should().BeTrue();
        refunded.Error.Code.Should().Be(code);
        refunded.Error.Description.Should().Be(message);
        payment.Refunds.Should().BeEmpty();
        await gateway.DidNotReceiveWithAnyArgs().RefundAsync(default!, default);
        await ledger.DidNotReceiveWithAnyArgs().PostAsync(default!, default);
    }

    // ── Fixtures ─────────────────────────────────────────────────────────────────────────────

    private FinancialIdentityService Identities(FakeErasedMembers erased)
    {
        var provisioning = Substitute.For<IWalletProvisioningPolicy>();
        provisioning.WalletsFor(Arg.Any<FinancialAccountType>(), Arg.Any<string>()).Returns([WalletType.Primary]);

        return new FinancialIdentityService(
            _accounts, _wallets, provisioning, erased, Guids(), Clock(),
            Microsoft.Extensions.Options.Options.Create(new FinancialOptions()));
    }

    private void Holds(FinancialAccount account) =>
        _accounts.FindByOwnerAsync(account.OwnerId, account.AccountType, Arg.Any<CancellationToken>()).Returns(account);

    private void Primary(Wallet wallet) =>
        _wallets
            .FindByAccountAsync(
                Arg.Any<FinancialAccountId>(), WalletType.Primary, "GBP", Arg.Any<CancellationToken>())
            .Returns(wallet);

    private void Platform(WalletType kind, Wallet wallet) =>
        _wallets.FindPlatformWalletAsync(kind, "GBP", Arg.Any<CancellationToken>()).Returns(wallet);

    /// <summary>Credited through the aggregate, so the balance is one the domain would produce.</summary>
    private static Wallet Funded(long minorUnits)
    {
        var wallet = FinancialTestData.Wallet_();
        wallet.Apply(LedgerEntry.Append(
            LedgerEntryId.New(), wallet.Id, TransactionId.New(), wallet.NextSequence, LedgerEntryType.Credit,
            LedgerDirection.Credit, LedgerBucket.Available, Money.FromMinorUnits(minorUnits, "GBP"), 0,
            FinancialTestData.Stamp(), Now));

        return wallet;
    }

    /// <summary>A payment of 25.00 that was taken.</summary>
    private static PaymentIntent Taken(PaymentMethodKind method, PaymentPurpose purpose)
    {
        var payment = PaymentIntent.Create(
            PaymentIntentId.New(), Guid.NewGuid(), FinancialAccountId.New(), FinancialTestData.Gbp_(25m), method,
            "A test payment", Now, purpose: purpose);
        payment.Submit(Guid.NewGuid(), Now);
        payment.Authorize(Guid.NewGuid(), GatewayReference.Create("simulated", "ref-1", "authorized"), Now);
        payment.Capture(payment.Amount, Now);

        return payment;
    }

    private static IGuidGenerator Guids()
    {
        var guids = Substitute.For<IGuidGenerator>();
        guids.NewSequentialGuid().Returns(_ => Guid.NewGuid());

        return guids;
    }

    private static IClock Clock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        return clock;
    }
}
