using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Privacy;

/// <summary>
/// The money an organization still holds, asked for before it is deleted (1 Jan 2027): what was given to its fundraisers
/// and not recorded as spent, what is in its wallet, and what somebody who paid it asks back. The same money holds up the
/// account of the last person who runs one (<see cref="FinancialDeletionBlockers"/>), and in the same words.
/// </summary>
public sealed class OrganizationMoneyHold : IOrganizationDeletionHold
{
    private readonly ICampaignRepository _fundraisers;
    private readonly IDonationCauseRepository _causes;
    private readonly IWalletRepository _wallets;
    private readonly IRefundRequestRepository _refunds;

    public OrganizationMoneyHold(
        ICampaignRepository fundraisers,
        IDonationCauseRepository causes,
        IWalletRepository wallets,
        IRefundRequestRepository refunds)
    {
        _fundraisers = fundraisers;
        _causes = causes;
        _wallets = wallets;
        _refunds = refunds;
    }

    public async Task<string?> FindAsync(Guid organizationId, CancellationToken cancellationToken = default) =>
        await InFundraisersAsync(organizationId, cancellationToken)
        ?? await AskedBackAsync(organizationId, cancellationToken)
        ?? await InWalletsAsync(organizationId, cancellationToken);

    private async Task<string?> InFundraisersAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        foreach (var fundraiser in await _fundraisers.ListUnfinishedOfAsync(organizationId, cancellationToken))
        {
            var cause = await _causes.FindAsync(fundraiser.CauseId!, cancellationToken);

            if (FinancialDeletionBlockers.StillIn(fundraiser, cause) is { } held)
            {
                return $"Your organisation’s fundraiser “{fundraiser.Title}” still holds "
                    + $"{FinancialDeletionBlockers.Words(held)} in donations. Settle the money and close it first.";
            }
        }

        return null;
    }

    /// <summary>Asked before the wallet: whoever empties that first has nothing left to give back.</summary>
    private async Task<string?> AskedBackAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var open = await _refunds.ListOpenAgainstAsync(
            organizationId, FinancialAccountType.Organization, cancellationToken);

        return open.Count == 0
            ? null
            : $"Somebody who paid your organisation asks for {FinancialDeletionBlockers.Words(open[0].Amount)} back. "
                + "Give it back, or wait until Diaspora has decided.";
    }

    private async Task<string?> InWalletsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        foreach (var wallet in await _wallets.ListByOwnerAsync(organizationId, cancellationToken))
        {
            var held = wallet.AvailableMinorUnits + wallet.PendingMinorUnits;

            if (wallet.WalletType == WalletType.Primary && held > 0)
            {
                var amount = Money.FromMinorUnits(held, wallet.Currency, wallet.Exponent);

                return $"Your organisation’s {wallet.Currency} wallet holds "
                    + $"{FinancialDeletionBlockers.Words(amount)}. Take it out first.";
            }
        }

        return null;
    }
}
