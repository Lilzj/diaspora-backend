using System.Globalization;
using System.Runtime.CompilerServices;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Modules.Financial.Extensibility.Campaigns;
using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Modules.Financial.Application.Privacy;

/// <summary>
/// The money a member must settle before their account can be deleted (owner's decision, 21 Dec 2026):
/// a wallet holding money they could withdraw, a withdrawal or a refund still on its way, and a
/// fundraiser still holding donations.
/// <para>
/// <b>Only money that is the member's to take out.</b> The primary wallet is the one a withdrawal
/// draws on; converted reward points land in it as pending money, so pending counts too. Promotional
/// credit cannot be withdrawn and is forfeited, as are reward points not yet converted: the preview
/// says so, and neither refuses anything.
/// </para>
/// <para>
/// <b>Reads, and creates nothing.</b> A member's financial account and wallets are looked up by owner,
/// never through <c>FinancialIdentityService.GetOrCreateAsync</c>, which would open an account for a
/// member who never had one while asking whether they hold money.
/// </para>
/// </summary>
public sealed class FinancialDeletionBlockers : IAccountDeletionBlockerProvider
{
    /// <summary>Campaigns read per page while walking a member's own.</summary>
    private const int CampaignPage = 50;

    /// <summary>
    /// Withdrawals read per status. One unfinished withdrawal is enough to refuse, so a member with
    /// more than this many is refused all the same; the page only bounds how many the answer lists.
    /// </summary>
    private const int WithdrawalPage = FinancialLimits.MaxLedgerPageSize;

    /// <summary>A withdrawal in either of these still holds the member's money.</summary>
    private static readonly WithdrawalStatus[] Unfinished = [WithdrawalStatus.Requested, WithdrawalStatus.Processing];

    private readonly IWalletRepository _wallets;
    private readonly IWithdrawalRepository _withdrawals;
    private readonly IRefundRequestRepository _refunds;
    private readonly ICampaignRepository _campaigns;
    private readonly IDonationCauseRepository _causes;
    private readonly ICampaignOrganizerAuthority _organizations;

    public FinancialDeletionBlockers(
        IWalletRepository wallets,
        IWithdrawalRepository withdrawals,
        IRefundRequestRepository refunds,
        ICampaignRepository campaigns,
        IDonationCauseRepository causes,
        ICampaignOrganizerAuthority organizations)
    {
        _wallets = wallets;
        _withdrawals = withdrawals;
        _refunds = refunds;
        _campaigns = campaigns;
        _causes = causes;
        _organizations = organizations;
    }

    public string Module => FinancialModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var blockers = new List<AccountDeletionBlocker>();

        var runByNobodyElse = await _organizations.FindRunByNobodyElseAsync(userId, cancellationToken);

        await AddWalletsAsync(userId, runByNobodyElse, blockers, cancellationToken);
        await AddWithdrawalsAsync(userId, blockers, cancellationToken);
        await AddRefundsAsync(userId, runByNobodyElse, blockers, cancellationToken);
        await AddCampaignsAsync(userId, runByNobodyElse, blockers, cancellationToken);

        return blockers;
    }

    /// <summary>
    /// A member's wallets are keyed by their own identifier: their account's owner is them. An organization's are keyed by
    /// its own, and nobody would be left to take the money out of one that only this member runs.
    /// </summary>
    private async Task AddWalletsAsync(
        Guid userId,
        IReadOnlySet<Guid> runByNobodyElse,
        List<AccountDeletionBlocker> blockers,
        CancellationToken cancellationToken)
    {
        await AddWalletsOfAsync(userId, "Your", "Withdraw or spend it first.", blockers, cancellationToken);

        foreach (var organization in runByNobodyElse)
        {
            await AddWalletsOfAsync(
                organization, "Your organisation’s", "Take it out first.", blockers, cancellationToken);
        }
    }

    private async Task AddWalletsOfAsync(
        Guid ownerId,
        string whose,
        string whatToDo,
        List<AccountDeletionBlocker> blockers,
        CancellationToken cancellationToken)
    {
        foreach (var wallet in await _wallets.ListByOwnerAsync(ownerId, cancellationToken))
        {
            if (wallet.WalletType != WalletType.Primary)
            {
                continue;
            }

            var held = wallet.AvailableMinorUnits + wallet.PendingMinorUnits;
            if (held <= 0)
            {
                continue;
            }

            var amount = Money.FromMinorUnits(held, wallet.Currency, wallet.Exponent);

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.WalletBalance,
                $"{whose} {wallet.Currency} wallet holds {Words(amount)}. {whatToDo}",
                wallet.Id.Value,
                SubjectName: null,
                amount.Amount,
                amount.Currency));
        }
    }

    private async Task AddWithdrawalsAsync(
        Guid userId, List<AccountDeletionBlocker> blockers, CancellationToken cancellationToken)
    {
        foreach (var status in Unfinished)
        {
            var withdrawals = await _withdrawals.ListForUserAsync(
                userId, status, before: null, excludeIds: [], WithdrawalPage, cancellationToken);

            foreach (var withdrawal in withdrawals)
            {
                blockers.Add(new AccountDeletionBlocker(
                    Module,
                    AccountDeletionBlockerKind.PendingWithdrawal,
                    status == WithdrawalStatus.Requested
                        ? $"Your withdrawal of {Words(withdrawal.Gross)} has not been sent yet. Wait for it to arrive, or cancel it."
                        : $"Your withdrawal of {Words(withdrawal.Gross)} is on its way. Wait for it to arrive.",
                    withdrawal.Id.Value,
                    SubjectName: null,
                    withdrawal.Gross.Amount,
                    withdrawal.Currency));
            }
        }
    }

    private async Task AddRefundsAsync(
        Guid userId,
        IReadOnlySet<Guid> runByNobodyElse,
        List<AccountDeletionBlocker> blockers,
        CancellationToken cancellationToken)
    {
        foreach (var request in await _refunds.ListUnsettledForUserAsync(userId, cancellationToken))
        {
            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.PendingRefund,
                request.Status == RefundRequestStatus.Requested
                    ? $"Your refund request for {Words(request.Amount)} has not been answered yet. Wait for the answer, or withdraw the request."
                    : $"Your refund of {Words(request.Amount)} was agreed and has not been paid yet. Wait for it to arrive.",
                request.Id.Value,
                SubjectName: null,
                request.Amount.Amount,
                request.Currency));
        }

        // Somebody else waits for money that this member was paid. Without them there is no wallet to take it from.
        await AddAskedBackAsync(userId, FinancialAccountType.Personal, "paid you", blockers, cancellationToken);

        foreach (var organization in runByNobodyElse)
        {
            await AddAskedBackAsync(
                organization, FinancialAccountType.Organization, "paid your organisation", blockers, cancellationToken);
        }
    }

    private async Task AddAskedBackAsync(
        Guid payeeId,
        FinancialAccountType payeeType,
        string whom,
        List<AccountDeletionBlocker> blockers,
        CancellationToken cancellationToken)
    {
        foreach (var request in await _refunds.ListOpenAgainstAsync(payeeId, payeeType, cancellationToken))
        {
            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.PendingRefund,
                $"Somebody who {whom} asks for {Words(request.Amount)} back. Give it back, or wait until Diaspora has decided.",
                request.PaymentIntentId.Value,
                SubjectName: null,
                request.Amount.Amount,
                request.Currency));
        }
    }

    /// <summary>
    /// Every fundraiser that is still running and holds money only this member could settle.
    /// <para>
    /// <b>Not every one they started (23 Dec 2026).</b> An organization's fundraiser is settled by whoever runs the
    /// organization's fundraising. Somebody who has left the committee cannot do it any more, and was told to all the
    /// same, so their account could never be deleted; somebody who had not left waited for money that those who stay
    /// can settle just as well.
    /// </para>
    /// </summary>
    private async Task AddCampaignsAsync(
        Guid userId,
        IReadOnlySet<Guid> runByNobodyElse,
        List<AccountDeletionBlocker> blockers,
        CancellationToken cancellationToken)
    {
        await foreach (var campaign in WalkAsync(
            new CampaignFilter { ViewerUserId = userId, OrganizedByViewerOnly = true }, cancellationToken))
        {
            if (campaign.OrganizationId is null)
            {
                await AddCampaignAsync(campaign, "Your fundraiser", blockers, cancellationToken);
            }
        }

        foreach (var organization in runByNobodyElse)
        {
            await foreach (var campaign in WalkAsync(
                new CampaignFilter { ViewerUserId = userId, OrganizationId = organization }, cancellationToken))
            {
                await AddCampaignAsync(campaign, "Your organisation’s fundraiser", blockers, cancellationToken);
            }
        }
    }

    /// <summary>
    /// What a fundraiser holds is what its cause raised, less what was recorded as spent: the figure its own page
    /// shows as remaining.
    /// </summary>
    private async Task AddCampaignAsync(
        Campaign campaign, string whose, List<AccountDeletionBlocker> blockers, CancellationToken cancellationToken)
    {
        if (await HeldAsync(campaign, cancellationToken) is { } held)
        {
            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.CampaignHoldingDonations,
                $"{whose} “{campaign.Title}” still holds {Words(held)} in donations. Settle the money and close it first.",
                campaign.Id.Value,
                campaign.Title,
                held.Amount,
                held.Currency));
        }
    }

    /// <summary>
    /// Everything a search finds, to the end: a page of finished fundraisers says nothing about the next one, and
    /// the money left in it is what this check exists for.
    /// </summary>
    private async IAsyncEnumerable<Campaign> WalkAsync(
        CampaignFilter filter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        DateTimeOffset? before = null;
        List<Guid> seenAtBoundary = [];

        while (true)
        {
            var page = await _campaigns.SearchAsync(
                filter with { Before = before, ExcludeIds = seenAtBoundary, Take = CampaignPage }, cancellationToken);

            foreach (var campaign in page)
            {
                yield return campaign;
            }

            if (page.Count < CampaignPage)
            {
                yield break;
            }

            // The next page starts at the last one's moment, inclusive, less what was already read
            // there: campaigns created in the same instant are split across pages otherwise. A page
            // that ends where it began is all one instant, so what was read there before still counts.
            var boundary = page[^1].CreatedAt;

            if (boundary != before)
            {
                seenAtBoundary = [];
            }

            seenAtBoundary.AddRange(page
                .Where(campaign => campaign.CreatedAt == boundary)
                .Select(campaign => campaign.Id.Value));

            before = boundary;
        }
    }

    /// <summary>The money a running fundraiser still holds, or null when it holds none.</summary>
    private async Task<Money?> HeldAsync(Campaign campaign, CancellationToken cancellationToken)
    {
        if (CampaignTransitions.IsTerminal(campaign.Status) || campaign.CauseId is not { } causeId)
        {
            return null;
        }

        return StillIn(campaign, await _causes.FindAsync(causeId, cancellationToken));
    }

    /// <summary>What a fundraiser raised and nobody has recorded as spent, or null when that is nothing.</summary>
    internal static Money? StillIn(Campaign campaign, DonationCause? cause)
    {
        var remaining = (cause?.RaisedMinorUnits ?? 0) - campaign.DisbursedMinorUnits;

        return remaining > 0
            ? Money.FromMinorUnits(remaining, campaign.Currency, campaign.Exponent)
            : null;
    }

    /// <summary>"7,500.00 GBP": the amount in the currency's own decimal places, and its code.</summary>
    internal static string Words(Money money) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{money.Amount.ToString("N" + money.Exponent.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)} {money.Currency}");
}
