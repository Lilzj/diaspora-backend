using Diaspora.Modules.Financial.Application.Privacy;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>What is in an organisation's wallet is settled before the organisation is deleted (1 Jan 2027).</summary>
public sealed class OrganizationMoneyHoldTests
{
    private static readonly DateTimeOffset Now = FinancialTestData.Now;

    private readonly Guid _organization = Guid.NewGuid();
    private readonly List<Wallet> _wallets = [];
    private readonly List<RefundRequest> _askedBack = [];

    [Fact]
    public async Task Nothing_held_is_nothing_in_the_way()
    {
        _wallets.Add(Holding(WalletType.Primary, held: 0));

        (await FindAsync()).Should().BeNull();
    }

    [Theory]
    [InlineData(LedgerBucket.Available)]
    [InlineData(LedgerBucket.Pending)]
    public async Task Money_in_its_wallet_is_taken_out_first(LedgerBucket bucket)
    {
        _wallets.Add(Holding(WalletType.Primary, held: 2500, bucket));

        (await FindAsync()).Should().Be("Your organisation’s GBP wallet holds 25.00 GBP. Take it out first.");
    }

    [Fact]
    public async Task Credit_that_can_only_be_spent_here_is_not()
    {
        _wallets.Add(Holding(WalletType.Promotional, held: 2500));

        (await FindAsync()).Should().BeNull();
    }

    /// <summary>Said before what the wallet holds: whoever empties that first has nothing left to give back.</summary>
    [Fact]
    public async Task Somebody_who_waits_for_their_money_is_answered_before_that()
    {
        _wallets.Add(Holding(WalletType.Primary, held: 2500));
        _askedBack.Add(RefundRequest.Raise(
            RefundRequestId.New(), PaymentIntentId.New(), Guid.NewGuid(), Money.FromAmount(12.50m, "GBP"),
            RefundReason.NotDelivered, "Nobody was at the door.", Now));

        (await FindAsync()).Should().Be(
            "Somebody who paid your organisation asks for 12.50 GBP back. Give it back, or wait until Diaspora has decided.");
    }

    private Task<string?> FindAsync()
    {
        var wallets = Substitute.For<IWalletRepository>();
        wallets.ListByOwnerAsync(_organization, Arg.Any<CancellationToken>()).Returns(_wallets.ToList());

        var fundraisers = Substitute.For<ICampaignRepository>();
        fundraisers.ListUnfinishedOfAsync(default, default).ReturnsForAnyArgs(new List<Campaign>());

        var refunds = Substitute.For<IRefundRequestRepository>();
        refunds.ListOpenAgainstAsync(default, default, default).ReturnsForAnyArgs(new List<RefundRequest>());
        refunds.ListOpenAgainstAsync(_organization, FinancialAccountType.Organization, Arg.Any<CancellationToken>())
            .Returns(_askedBack.ToList());

        return new OrganizationMoneyHold(fundraisers, Substitute.For<IDonationCauseRepository>(), wallets, refunds)
            .FindAsync(_organization);
    }

    private Wallet Holding(WalletType type, long held, LedgerBucket bucket = LedgerBucket.Available)
    {
        var wallet = Wallet.Open(
            WalletId.New(),
            FinancialAccountId.New(),
            _organization,
            FinancialAccountType.Organization,
            type,
            "GBP",
            Now);

        if (held > 0)
        {
            wallet.Apply(LedgerEntry.Append(
                LedgerEntryId.New(),
                wallet.Id,
                TransactionId.New(),
                wallet.NextSequence,
                LedgerEntryType.Payment,
                LedgerDirection.Credit,
                bucket,
                Money.FromMinorUnits(held, "GBP"),
                balanceBefore: 0,
                FinancialTestData.Stamp(),
                Now));
        }

        return wallet;
    }
}
