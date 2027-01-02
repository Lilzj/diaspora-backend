using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Modules.Financial.Extensibility.Payouts;
using Diaspora.Modules.Financial.Extensibility.Settlement;
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a payout provider answers is kept, whatever its length, and one withdrawal does not hold up the next
/// (2 Jan 2027).
/// <para>
/// On PostgreSQL, because SQLite keeps a text of any length in any column. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class PayoutAnswersPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const long Funds = 10_000;
    private const long Asked = 1_000;

    /// <summary>An error page in place of an answer, and longer than any column that takes it.</summary>
    private static readonly string Long = "The bank answered: " + new string('x', 3_000);

    public PayoutAnswersPostgresTests(PostgresWebApplicationFactory factory) : base(factory)
    {
        factory.EnsureDatabaseCreated();
        factory.Settlement.Reset();
        factory.Status.Reset();
        factory.Reconciliation.Reset();
    }

    [PostgresFact]
    public async Task A_long_refusal_gives_the_money_back()
    {
        var withdrawal = await AskAsync();
        Factory.Settlement.Accepts = false;
        Factory.Settlement.Refusal = Long;

        await PassAsync();

        await GaveBackAsync(withdrawal);
    }

    [PostgresFact]
    public async Task A_long_refusal_that_comes_later_gives_the_money_back()
    {
        var withdrawal = await AskAsync();
        Factory.Settlement.Unresolved = true;
        await PassAsync();
        (await ReadAsync(withdrawal)).Status.Should().Be(WithdrawalStatus.Processing);

        await AnHourLaterAsync(withdrawal);
        Factory.Status.Answers = SettlementOutcome.Refused("test.returned", Long);
        await PassAsync();

        await GaveBackAsync(withdrawal);
    }

    [PostgresFact]
    public async Task A_long_answer_that_says_nothing_keeps_the_money_held()
    {
        var withdrawal = await AskAsync();
        Factory.Settlement.Unresolved = true;
        await PassAsync();

        await AnHourLaterAsync(withdrawal);
        Factory.Status.Answers = SettlementOutcome.Unresolved("test.unknown", Long);
        await PassAsync();

        var now = await ReadAsync(withdrawal);
        now.Status.Should().Be(WithdrawalStatus.Processing);
        now.FailureMessage.Should().StartWith("The bank answered: ");
        (await WalletAsync(withdrawal)).ReservedMinorUnits.Should().Be(Asked);
    }

    /// <summary>
    /// The provider's own message about the first one arrives before its answer does, so the pass holds an old copy of
    /// it. The message stands, and the second one is sent all the same.
    /// </summary>
    [PostgresFact]
    public async Task One_that_was_settled_meanwhile_does_not_hold_up_the_next()
    {
        var (first, second) = (await AskAsync(), await AskAsync());
        Factory.Settlement.Meanwhile = async instruction =>
        {
            if (instruction.Reference == first.ToString("N"))
            {
                await CompleteAsync(first);
            }
        };

        await PassAsync();

        foreach (var withdrawal in new[] { first, second })
        {
            (await ReadAsync(withdrawal)).Status.Should().Be(WithdrawalStatus.Completed);
            var wallet = await WalletAsync(withdrawal);
            (wallet.ReservedMinorUnits, wallet.AvailableMinorUnits).Should().Be((0, Funds - Asked), "it was paid once");
        }
    }

    [PostgresFact]
    public async Task One_that_was_taken_back_meanwhile_is_not_sent()
    {
        var (first, second) = (await AskAsync(), await AskAsync());
        Factory.Settlement.Meanwhile = async instruction =>
        {
            if (instruction.Reference == first.ToString("N"))
            {
                await TakeBackAsync(second);
            }
        };

        await PassAsync();

        Factory.Settlement.Submitted.Should().ContainSingle().Which.Reference.Should().Be(first.ToString("N"));
        (await ReadAsync(second)).Status.Should().Be(WithdrawalStatus.Cancelled);
        var wallet = await WalletAsync(second);
        (wallet.ReservedMinorUnits, wallet.AvailableMinorUnits).Should().Be((0, Funds), "all of it is theirs again");
    }

    /// <summary>
    /// The same for the list of what the provider paid: one line of it that cannot be saved leaves the others to be
    /// compared. The database refuses the first one here, whatever it is that refuses it in earnest.
    /// </summary>
    [PostgresFact]
    public async Task A_line_of_the_providers_list_that_cannot_be_saved_does_not_hold_up_the_next()
    {
        var (first, second) = (await AskAsync(), await AskAsync());
        Factory.Settlement.Unresolved = true;
        await PassAsync();

        foreach (var withdrawal in new[] { first, second })
        {
            Factory.Reconciliation.Add(new PayoutReconciliationRecord
            {
                Provider = FakeSettlementProvider.ProviderName,
                ProviderReference = Long,
                Reference = withdrawal.ToString("N"),
                AmountMinorUnits = Asked,
                Currency = "GBP",
                Status = "paid",
                OccurredAt = DateTimeOffset.UtcNow
            });
        }

        await RefusingAsync(first, () => PassAsync<PayoutReconciliationSweep>());

        (await ReadAsync(first)).Status.Should().Be(WithdrawalStatus.Processing, "it is compared again next time");
        (await WalletAsync(first)).ReservedMinorUnits.Should().Be(Asked);

        var paid = await ReadAsync(second);
        paid.Status.Should().Be(WithdrawalStatus.Completed);
        paid.SettlementReference.Should().StartWith("The bank answered: ");
        (await WalletAsync(second)).ReservedMinorUnits.Should().Be(0);

        await PassAsync<PayoutReconciliationSweep>();
        (await ReadAsync(first)).Status.Should().Be(WithdrawalStatus.Completed);
    }

    private async Task GaveBackAsync(Guid id)
    {
        var withdrawal = await ReadAsync(id);
        withdrawal.Status.Should().Be(WithdrawalStatus.Failed);
        withdrawal.FailureMessage.Should().StartWith("The bank answered: ");

        var wallet = await WalletAsync(id);
        (wallet.ReservedMinorUnits, wallet.AvailableMinorUnits).Should().Be((0, Funds), "all of it is theirs again");
    }

    /// <summary>A member with money, and a withdrawal of some of it that waits to be sent.</summary>
    private async Task<Guid> AskAsync()
    {
        // Not the suite's counter. See PostgresRaceTests.
        var (_, auth) = await RegisterVerifiedMemberAsync($"+23480{Random.Shared.Next(10_000_000, 100_000_000)}");
        await Factory.DrainOutboxAsync();
        var member = auth.User.Id;

        return await InScopeAsync(async services =>
        {
            var identities = services.GetRequiredService<FinancialIdentityService>();
            var account = await identities.GetOrCreateAsync(member, FinancialAccountType.Personal, "GBP");
            await identities.EnsureWalletsAsync(account, "GBP");
            await identities.ActivateAsync(account);
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

            var wallet = (await identities.PrimaryWalletAsync(account, "GBP"))!;
            var clearing = (await identities.PlatformWalletAsync(WalletType.Clearing, "GBP"))!;
            var funds = Money.FromMinorUnits(Funds, "GBP");

            LedgerPostingLeg Leg(Wallet of, LedgerDirection direction) => new()
            {
                WalletId = of.Id, Direction = direction, Amount = funds, EntryType = LedgerEntryType.Adjustment
            };

            var posted = await services.GetRequiredService<ILedgerPostingService>().PostAsync(new LedgerPostingRequest
            {
                TransactionType = TransactionType.Adjustment,
                Amount = funds,
                Description = "Money for a test",
                Audit = AuditStamp.Create(FinancialActor.System("tests"), FinancialSource.System, "A test."),
                Reference = $"test:{Guid.NewGuid():N}",
                Legs = [Leg(clearing, LedgerDirection.Debit), Leg(wallet, LedgerDirection.Credit)]
            });
            posted.IsSuccess.Should().BeTrue();

            var destination = PayoutDestination.Register(
                PayoutDestinationId.New(), member, account.Id, PayoutDestinationKind.BankAccount,
                "Barclays \u2022\u2022\u2022\u20224417", "GBP", DateTimeOffset.UtcNow, countryCode: "GB");
            destination.Verify(DateTimeOffset.UtcNow, FakeSettlementProvider.ProviderName, "tok_verified");
            services.GetRequiredService<IPayoutDestinationRepository>().Add(destination);

            var withdrawal = Withdrawal.Request(
                WithdrawalId.New(), member, account.Id, wallet.Id, destination.Id, destination.Label,
                Money.FromMinorUnits(Asked, "GBP"), Money.FromMinorUnits(0, "GBP"), DateTimeOffset.UtcNow);
            services.GetRequiredService<IWithdrawalRepository>().Add(withdrawal);
            (await services.GetRequiredService<WithdrawalProcessor>().HoldAsync(withdrawal)).IsSuccess.Should().BeTrue();
            await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

            return withdrawal.Id.Value;
        });
    }

    private Task<bool> CompleteAsync(Guid id) => InScopeAsync(async services =>
    {
        var withdrawals = services.GetRequiredService<IWithdrawalRepository>();
        var withdrawal = (await withdrawals.FindAsync(WithdrawalId.From(id)))!;
        withdrawal.MarkCompleted(DateTimeOffset.UtcNow, "tr_from_the_callback");
        (await services.GetRequiredService<WithdrawalProcessor>().PayOutAsync(withdrawal)).IsSuccess.Should().BeTrue();
        withdrawals.Update(withdrawal);

        return await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync() > 0;
    });

    private Task<bool> TakeBackAsync(Guid id) => InScopeAsync(async services =>
    {
        var withdrawals = services.GetRequiredService<IWithdrawalRepository>();
        var withdrawal = (await withdrawals.FindAsync(WithdrawalId.From(id)))!;
        withdrawal.Cancel(DateTimeOffset.UtcNow);
        (await services.GetRequiredService<WithdrawalProcessor>().ReleaseAsync(withdrawal, "Taken back."))
            .IsSuccess.Should().BeTrue();
        withdrawals.Update(withdrawal);

        return await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync() > 0;
    });

    private Task<int> AnHourLaterAsync(Guid id) => InScopeAsync(async services =>
    {
        var db = services.GetRequiredService<DiasporaDbContext>();
        var withdrawal = await db.Set<Withdrawal>().SingleAsync(one => one.Id == WithdrawalId.From(id));
        db.Entry(withdrawal).Property(nameof(Withdrawal.ProcessingStartedAt)).CurrentValue =
            DateTimeOffset.UtcNow.AddHours(-1);

        return await db.SaveChangesAsync();
    });

    private Task PassAsync() => PassAsync<WithdrawalProcessingSweep>();

    private Task PassAsync<TSweep>() where TSweep : FinancialSweep =>
        Factory.Services.GetServices<IHostedService>().OfType<TSweep>().Single().RunOnceAsync();

    /// <summary>Does the work while the database refuses to complete one withdrawal.</summary>
    private async Task RefusingAsync(Guid id, Func<Task> work)
    {
        var table = await InScopeAsync(services =>
        {
            var type = services.GetRequiredService<DiasporaDbContext>().Model.FindEntityType(typeof(Withdrawal))!;

            return Task.FromResult($"\"{type.GetSchema()}\".\"{type.GetTableName()}\"");
        });

        await RunSqlAsync(
            $"ALTER TABLE {table} ADD CONSTRAINT refused_in_a_test "
            + $"CHECK (\"Id\" <> '{id}' OR \"Status\" <> '{WithdrawalStatus.Completed}')");

        try
        {
            await work();
        }
        finally
        {
            await RunSqlAsync($"ALTER TABLE {table} DROP CONSTRAINT refused_in_a_test");
        }
    }

    private Task<int> RunSqlAsync(string sql) => InScopeAsync(services =>
        services.GetRequiredService<DiasporaDbContext>().Database.ExecuteSqlRawAsync(sql));

    private Task<Withdrawal> ReadAsync(Guid id) => InScopeAsync(services =>
        services.GetRequiredService<DiasporaDbContext>().Set<Withdrawal>().AsNoTracking()
            .SingleAsync(one => one.Id == WithdrawalId.From(id)));

    private async Task<Wallet> WalletAsync(Guid id)
    {
        var wallet = (await ReadAsync(id)).WalletId;

        return await InScopeAsync(services =>
            services.GetRequiredService<DiasporaDbContext>().Set<Wallet>().AsNoTracking()
                .SingleAsync(one => one.Id == wallet));
    }

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        using var scope = Factory.Services.CreateScope();

        return await work(scope.ServiceProvider);
    }
}
