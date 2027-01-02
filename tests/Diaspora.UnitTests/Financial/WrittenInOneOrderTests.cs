using Diaspora.Application.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Infrastructure.Ledger;
using Diaspora.Modules.Financial.Infrastructure.Provisioning;
using Diaspora.Modules.Financial.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// A save writes the rows of a table in the order of their ids. Two requests that write the same rows must do it in the
/// same order, or each waits for the other (1 Jan 2027). Here every id is lower than the one before it, which is what
/// chance does now and then with two of the same millisecond. What the database makes of it is in
/// <c>DirectPaymentRaceTests</c>.
/// </summary>
public sealed class WrittenInOneOrderTests
{
    private readonly IWalletRepository _wallets = Substitute.For<IWalletRepository>();
    private readonly IGuidGenerator _guids = Substitute.For<IGuidGenerator>();
    private readonly IClock _clock = Substitute.For<IClock>();

    public WrittenInOneOrderTests()
    {
        var made = 0;

        _clock.UtcNow.Returns(FinancialTestData.Now);
        _guids.NewSequentialGuid().Returns(_ => Guid.CreateVersion7(FinancialTestData.Now.AddSeconds(-made++)));
    }

    [Theory]
    [InlineData(FinancialAccountType.Personal)]
    [InlineData(FinancialAccountType.Organization)]
    [InlineData(FinancialAccountType.Platform)]
    public async Task The_wallets_of_an_account_are_written_in_the_order_of_the_policy(FinancialAccountType type)
    {
        var policy = new DefaultWalletProvisioningPolicy();
        var account = FinancialAccount.Open(
            FinancialAccountId.New(), Guid.NewGuid(), type, "MUR", "Somebody", FinancialTestData.Now);
        var identities = new FinancialIdentityService(
            Substitute.For<IFinancialAccountRepository>(),
            _wallets,
            policy,
            new FakeErasedMembers(),
            _guids,
            _clock,
            Microsoft.Extensions.Options.Options.Create(new FinancialOptions()));

        var opened = await identities.EnsureWalletsAsync(account, "MUR");

        opened.Should().HaveCountGreaterThan(1);
        opened.OrderBy(wallet => wallet.Id.Value).Select(wallet => wallet.WalletType)
            .Should().Equal(policy.WalletsFor(type, "MUR"));
    }

    /// <summary>One pays the other, and the other pays back: the same two wallets, with the legs the other way round.</summary>
    [Fact]
    public async Task The_entries_of_a_posting_are_written_wallet_by_wallet_whichever_way_the_money_goes()
    {
        var (one, other) = (Funded(), Funded());
        var wallets = new[] { one.Id.Value, other.Id.Value }.Order().ToList();

        foreach (var (from, to) in new[] { (one, other), (other, one) })
        {
            var posted = await PostAsync(
                Leg(from, LedgerDirection.Debit, 300),
                Leg(to, LedgerDirection.Credit, 200),
                Leg(to, LedgerDirection.Credit, 100));

            var written = posted.Entries.OrderBy(entry => entry.Id.Value).ToList();

            written.Select(entry => entry.WalletId.Value).Distinct().Should().Equal(wallets);
            written.Where(entry => entry.WalletId == to.Id).Select(entry => entry.Amount.MinorUnits)
                .Should().Equal([200, 100], "within one wallet they stay as they were asked for");
            written.Where(entry => entry.WalletId == to.Id).Select(entry => entry.Sequence).Should().BeInAscendingOrder();
        }
    }

    private async Task<LedgerPostingResult> PostAsync(params LedgerPostingLeg[] legs)
    {
        var ledger = new LedgerPostingService(
            _wallets,
            Substitute.For<ILedgerEntryRepository>(),
            Substitute.For<IFinancialTransactionRepository>(),
            _guids,
            _clock);

        var posted = await ledger.PostAsync(new LedgerPostingRequest
        {
            TransactionType = TransactionType.Adjustment,
            Amount = legs[0].Amount,
            Description = "A movement",
            Audit = FinancialTestData.Stamp(),
            Legs = legs
        });

        posted.IsSuccess.Should().BeTrue();

        return posted.Value;
    }

    private static LedgerPostingLeg Leg(Wallet wallet, LedgerDirection direction, long minorUnits) => new()
    {
        WalletId = wallet.Id,
        Direction = direction,
        Amount = Money.FromMinorUnits(minorUnits, "GBP", 2),
        EntryType = LedgerEntryType.Adjustment
    };

    private Wallet Funded()
    {
        var wallet = FinancialTestData.Wallet_();

        wallet.Apply(LedgerEntry.Append(
            LedgerEntryId.New(),
            wallet.Id,
            TransactionId.New(),
            wallet.NextSequence,
            LedgerEntryType.Credit,
            LedgerDirection.Credit,
            LedgerBucket.Available,
            Money.FromMinorUnits(10_000, "GBP", 2),
            0,
            FinancialTestData.Stamp(),
            FinancialTestData.Now));
        _wallets.FindAsync(wallet.Id, Arg.Any<CancellationToken>()).Returns(wallet);

        return wallet;
    }
}
