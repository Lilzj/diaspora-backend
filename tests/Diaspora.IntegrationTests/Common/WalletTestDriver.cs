using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Diaspora.IntegrationTests.Common;

/// <summary>Rupees in a member's wallet: how they get there without a payment, and how many there are.</summary>
public static class WalletTestDriver
{
    /// <summary>
    /// Puts money into a wallet the way every other sum gets there: as two entries in the ledger. Less than nothing
    /// takes it out.
    /// </summary>
    public static async Task MoveIntoWalletAsync(
        this WebApplicationFactory<Api.Program> factory,
        Guid owner,
        decimal rupees,
        FinancialAccountType type = FinancialAccountType.Personal)
    {
        ArgumentNullException.ThrowIfNull(factory);

        using var scope = factory.Services.CreateScope();
        var services = scope.ServiceProvider;
        var identities = services.GetRequiredService<FinancialIdentityService>();

        var account = await identities.GetOrCreateAsync(owner, type, "MUR");
        var theirs = await identities.PrimaryWalletAsync(account, "MUR");
        var clearing = await identities.PlatformWalletAsync(WalletType.Clearing, "MUR");
        theirs.Should().NotBeNull();
        clearing.Should().NotBeNull();
        var amount = Money.FromAmount(Math.Abs(rupees), "MUR");

        LedgerPostingLeg Leg(Wallet wallet, LedgerDirection direction) => new()
        {
            WalletId = wallet.Id, Direction = direction, Amount = amount, EntryType = LedgerEntryType.Adjustment
        };

        var posted = await services.GetRequiredService<ILedgerPostingService>().PostAsync(new LedgerPostingRequest
        {
            TransactionType = TransactionType.Adjustment,
            Amount = amount,
            Description = "Money for a test",
            Audit = AuditStamp.Create(FinancialActor.System("tests"), FinancialSource.System, "A test."),
            Reference = $"test:{Guid.NewGuid():N}",
            Legs =
            [
                Leg(rupees > 0 ? clearing! : theirs!, LedgerDirection.Debit),
                Leg(rupees > 0 ? theirs! : clearing!, LedgerDirection.Credit)
            ]
        });

        posted.IsSuccess.Should().BeTrue(posted.IsFailure ? posted.Error.Description : null);
        await services.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>What is in somebody's wallet, in rupees.</summary>
    public static async Task<decimal> RupeesAsync(this WebApplicationFactory<Api.Program> factory, Guid owner) =>
        await factory.ReadAsync(db => db.Set<Wallet>().AsNoTracking()
            .Where(wallet => wallet.OwnerId == owner
                && wallet.WalletType == WalletType.Primary && wallet.Currency == "MUR")
            .SumAsync(wallet => wallet.AvailableMinorUnits)) / 100m;
}
