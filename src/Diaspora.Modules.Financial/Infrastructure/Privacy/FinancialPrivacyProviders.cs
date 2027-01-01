using System.Text.RegularExpressions;
using Diaspora.Modules.Financial.Application.Campaigns;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Advertising;
using Diaspora.Modules.Financial.Domain.Credits;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Invoices;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Memberships;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Placements;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.Promotions;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.Rewards;
using Diaspora.Modules.Financial.Domain.Subscriptions;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Financial.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class FinancialPrivacy
{
    public const string Module = FinancialModuleMetadata.Name;

    // Kept, because it is the record of money.
    public const string AccountDataSet = "financial account";
    public const string WalletsDataSet = "wallets";
    public const string UnsettledDataSet = "wallets that still hold money";
    public const string UnderReviewDataSet = "wallets under review";
    public const string StatementDataSet = "wallet statement";
    public const string PaymentsDataSet = "payments";
    public const string PaymentsReceivedDataSet = "payments from other members";
    public const string InvoicesDataSet = "invoices";
    public const string RefundRequestsDataSet = "refund requests";
    public const string SubscriptionsDataSet = "subscriptions";
    public const string PurchasesDataSet = "purchases";
    public const string PlacementsDataSet = "promoted placements";
    public const string PromotionsDataSet = "promotion codes you used";
    public const string MembershipFeesDataSet = "membership fees you paid";
    public const string DonationsDataSet = "donations";
    public const string RecurringDonationsDataSet = "recurring donations";
    public const string ContributionsDataSet = "community contributions";
    public const string WithdrawalsDataSet = "withdrawals";
    public const string CreditDataSet = "platform credit";
    public const string CreditRequestsDataSet = "requests to give you credit";
    public const string ConversionsDataSet = "points you turned into money";
    public const string AdsDataSet = "ad campaigns";
    public const string DestinationsInUseDataSet = "payout destinations money is on its way to";

    // Kept, because other people gave to it or run it.
    public const string FundraisersDataSet = "fundraisers";
    public const string FundraiserUpdatesDataSet = "updates on your fundraisers";
    public const string OrganisationFundraisersDataSet = "fundraisers and updates you posted for an organisation";
    public const string StaffDecisionsDataSet = "decisions you made about other members' money";

    // What is cleared from the rows that stay.
    public const string HolderDataSet = "your name on your financial account";
    public const string MessagesDataSet = "messages on your donations and contributions";
    public const string PayoutAddressesDataSet = "payout addresses on your withdrawals";
    public const string OrganizerDataSet = "your name, contact details and pictures on your fundraisers";
    public const string AdWordsDataSet = "the words and pictures of your ads";

    // Gone.
    public const string UnspentCreditDataSet = "unspent platform credit";
    public const string DestinationsDataSet = "payout destinations";
    public const string PointsDataSet = "reward points";
    public const string PointRequestsDataSet = "requests to give you points";
    public const string PledgesDataSet = "pledges of goods, time or skills";
    public const string UnpublishedFundraisersDataSet = "fundraisers that were never published";
    public const string UnpaidAdsDataSet = "ad campaigns that were never paid for";

    // In the export only.
    public const string PointsHistoryDataSet = "reward points history";
    public const string RewardHoldsWithheldDataSet = "reward holds";
    public const string StaffNotesWithheldDataSet = "staff notes on credit and points";

    /// <summary>How a payout destination says it is an account the member holds with Stripe.</summary>
    public const string StripeProvider = "stripe";

    /// <summary>Written on what is ended or closed. Staff read it, and a statement shows it.</summary>
    public const string AccountDeletedReason = "The account was deleted.";

    /// <summary>What the ledger says about credit given up. A line there can never be changed.</summary>
    public const string ForfeitDescription = "Unspent credit returned when the account was deleted";

    public const string UnsettledReason =
        "There is still money in it, so it stays open until somebody has settled it.";

    public const string UnderReviewReason =
        "Frozen pending review, so it is kept as it is until somebody has decided.";

    public const string UnspentCreditReason =
        "Credit we gave you goes back to us. It was never money you could take out.";

    public const string PointsReason = "Points you have not turned into money go with your account.";

    public const string DestinationInUseReason = "A payout is still on its way to it.";

    public const string FundraisersReason =
        "People gave to them, so they and their story stay, closed, and without your name or your pictures.";

    public const string OrganisationFundraisersReason = "They belong to the organisation, and stay with it.";

    public const string StaffDecisionsReason =
        "Decisions made as staff belong to the record of what they are about, and stay with it.";

    /// <summary>
    /// The one thing outside this platform that an erasure leaves standing: a member paid through Stripe has an
    /// account with Stripe, which only they can close.
    /// </summary>
    public const string StripeReason =
        "Your payout account with Stripe is yours, and we do not close it. Sign in to Stripe to close it.";

    /// <summary>Said after the reason for the statement, and only when it is true of theirs.</summary>
    public const string AddressInStatement =
        "Some lines written before December 2026 name the address a payout was sent to, and a line cannot be changed.";

    public const string RewardHoldsWithheldReason =
        "Whether points were ever held for review, and why, is the safety team's private record.";

    public const string StaffNotesWithheldReason =
        "What staff write to each other when they give or refuse credit or points is their private record.";

    /// <summary>
    /// Every donation this member gave, the anonymous ones included. Those name nobody, so they are found by who paid,
    /// or by who was signed in when one was made.
    /// <para>
    /// The payments are asked for without <c>AsNoTracking</c>, which belongs to a whole query and not to a part of
    /// one: said here, it would make the donations untracked too, and an erasure would change rows nobody saves.
    /// </para>
    /// </summary>
    public static IQueryable<Donation> GivenBy(
        this IQueryable<Donation> donations, DiasporaDbContext context, Guid member)
    {
        var payments = PaidBy(context, member);
        var stamp = member.ToString();

        return donations.Where(donation => donation.DonorUserId == member
            || (donation.DonorUserId == null
                && (payments.Any(payment => payment.Id == donation.PaymentIntentId)
                    || (donation.CreatedBy != null && donation.CreatedBy.Contains(stamp)))));
    }

    /// <summary>As the donations, for what was given to a fund: money, goods, time or skills.</summary>
    public static IQueryable<CommunityContribution> GivenBy(
        this IQueryable<CommunityContribution> contributions, DiasporaDbContext context, Guid member)
    {
        var payments = PaidBy(context, member);
        var stamp = member.ToString();

        return contributions.Where(contribution => contribution.ContributorUserId == member
            || (contribution.ContributorUserId == null
                && (payments.Any(payment => payment.Id == contribution.PaymentIntentId)
                    || (contribution.CreatedBy != null && contribution.CreatedBy.Contains(stamp)))));
    }

    private static IQueryable<PaymentIntent> PaidBy(DiasporaDbContext context, Guid member) =>
        context.Set<PaymentIntent>().IgnoreQueryFilters().Where(payment => payment.PayerUserId == member);
}

/// <summary>
/// Erases what is personal about a member's money, and keeps the books (22 Dec 2026, PR 6).
/// <para>
/// <b>The ledger is never touched.</b> Every entry, payment, invoice and receipt stays for as long as the law asks,
/// under an identifier that no longer names anybody. What goes is the person: the name on the account, what they
/// wrote on a gift or an advertisement, the address a payout went to, and everything that was never money at all.
/// </para>
/// <para>
/// <b>In this order, and the order is the safety.</b> First everything still running ends, so that nothing renews,
/// charges or pays into what comes next. Then credit the platform gave and they did not spend goes back, in one
/// balanced posting. Then the wallets and the account close, which is also how every later writer knows to stop
/// (<see cref="FinancialIdentityService"/>). Only then are names and words cleared, and the rest deleted. Each step
/// saves on its own, and a run that stopped in between picks up where it left off.
/// </para>
/// <para>
/// <b>A wallet with money in it is never closed.</b> A member's own money refuses the deletion long before this runs
/// (<c>FinancialDeletionBlockers</c>), so one found here is money that arrived in between. It stays open and the
/// receipt says so; it is never a reason to fail. A frozen one is left exactly as it is, because somebody is still
/// to decide about it.
/// </para>
/// <para>
/// <b>What people gave to stays readable.</b> A fundraiser that was published is closed and keeps its story and its
/// updates, without the name or the pictures of whoever ran it. One an organisation runs is the organisation's: it is
/// not closed, the name on it is not the member's, and its pictures stay on it.
/// </para>
/// </summary>
public sealed class FinancialDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly ILedgerPostingService _ledger;
    private readonly FinancialIdentityService _identities;
    private readonly FundraiserPictureClaimer _pictures;
    private readonly IErasureRetention _retention;
    private readonly IClock _clock;

    public FinancialDataErasureProvider(
        DiasporaDbContext dbContext,
        ILedgerPostingService ledger,
        FinancialIdentityService identities,
        FundraiserPictureClaimer pictures,
        IErasureRetention retention,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(pictures);
        ArgumentNullException.ThrowIfNull(retention);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _ledger = ledger;
        _identities = identities;
        _pictures = pictures;
        _retention = retention;
        _clock = clock;
    }

    public string Module => FinancialPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(userId, tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var plan = await PlanAsync(userId, tracking: true, cancellationToken);

        await EndAsync(plan, cancellationToken);
        await TakeBackCreditAsync(plan, cancellationToken);
        await CloseAsync(plan, cancellationToken);
        await ForgetAsync(plan, cancellationToken);
        await RemoveAsync(plan, cancellationToken);

        return Results(plan);
    }

    /// <summary>
    /// The first phase: everything that would act again by itself comes to an end, through the domain. A plan ends
    /// now and not when its period does, because there is nobody left to use the rest of it.
    /// </summary>
    private Task EndAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                plan.SubscriptionsRunning.ForEach(subscription => subscription.End(
                    SubscriptionStatus.Cancelled, FinancialPrivacy.AccountDeletedReason, now));
                plan.SchedulesRunning.ForEach(schedule => schedule.Cancel(now));
                plan.PlacementsRenewing.ForEach(placement => placement.SetAutoRenew(false, now));
                plan.AdsRunning.ForEach(ad => ad.Cancel(FinancialPrivacy.AccountDeletedReason, now));
                plan.CreditRequestsOpen.ForEach(
                    request => request.Withdraw(FinancialPrivacy.AccountDeletedReason, now));

                // The cause closes with its fundraiser, which is what makes "closed" mean the money stops.
                plan.FundraisersOpen.ForEach(fundraiser => fundraiser.MoveTo(
                    CampaignStatus.Closed, now, FinancialPrivacy.AccountDeletedReason));
                plan.CausesOpen.ForEach(cause => cause.Close(now));

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// The second phase: credit the platform gave and they did not spend goes back to the platform.
    /// <para>
    /// By what the wallet holds, and not by adding up grants: one that expired was marked and its credit left where
    /// it was. The grants still alive are revoked as well, so that nothing counts on them.
    /// </para>
    /// </summary>
    private Task TakeBackCreditAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                var now = _clock.UtcNow;

                foreach (var wallet in plan.CreditUnspent)
                {
                    await TakeBackAsync(wallet, now, cancellationToken);
                }

                plan.GrantsAlive.ForEach(grant => grant.Revoke(now));
            },
            cancellationToken);

    /// <summary>
    /// One balanced posting for one wallet. The reference is made from the wallet, so asking again finds the posting
    /// that is there.
    /// </summary>
    private async Task TakeBackAsync(Wallet wallet, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var platform = await _identities.PlatformWalletAsync(
            WalletType.Promotional, wallet.Currency, cancellationToken)
            ?? throw new InvalidOperationException(
                $"The platform has no {wallet.Currency} promotional wallet for credit to go back to. "
                + "The seeder opens them; check that it ran.");

        // A wallet from before wallets were opened active holds credit it was never able to spend, and one that is
        // not active cannot be debited.
        if (wallet.Status == WalletStatus.Pending)
        {
            wallet.Activate(now);
        }

        var amount = wallet.Available;

        var posting = await _ledger.PostAsync(
            new LedgerPostingRequest
            {
                TransactionType = TransactionType.Adjustment,
                Amount = amount,
                Description = FinancialPrivacy.ForfeitDescription,
                Audit = AuditStamp.Create(
                    FinancialActor.System(nameof(FinancialDataErasureProvider)),
                    FinancialSource.System,
                    FinancialPrivacy.ForfeitDescription),
                Legs =
                [
                    new LedgerPostingLeg
                    {
                        WalletId = wallet.Id,
                        Direction = LedgerDirection.Debit,
                        Amount = amount,
                        EntryType = LedgerEntryType.Adjustment
                    },
                    new LedgerPostingLeg
                    {
                        WalletId = platform.Id,
                        Direction = LedgerDirection.Credit,
                        Amount = amount,
                        EntryType = LedgerEntryType.Adjustment
                    }
                ],
                Reference = ForfeitReference(wallet)
            },
            cancellationToken);

        if (posting.IsFailure)
        {
            // Nothing the plan did not ask first can refuse it. If something does, the whole phase is let go and the
            // member's wallet stays as it was.
            throw new InvalidOperationException(
                $"The credit in wallet {wallet.Id.Value} could not be taken back: {posting.Error.Description}");
        }
    }

    private static string ForfeitReference(Wallet wallet) => $"erasure:credit:{wallet.Id.Value:N}";

    /// <summary>
    /// The third phase: the wallets that hold nothing, and the account.
    /// <para>
    /// The account closes whatever a wallet still holds. It is what every later writer asks, and money left in a
    /// wallet is settled by staff through the ledger, which does not ask the account.
    /// </para>
    /// </summary>
    private Task CloseAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                foreach (var wallet in plan.WalletsClosing.Where(HoldsNothing))
                {
                    wallet.Close(now, FinancialPrivacy.AccountDeletedReason);
                }

                plan.Accounts.ForEach(account => account.Close(now));

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>
    /// The fourth phase: what says who they were, on the rows that stay.
    /// <para>
    /// The pictures go with the references to them (23 Dec 2026). A fundraiser holds its pictures, and what something
    /// holds is not deleted with the member who uploaded it, so each module takes the files of what it forgets.
    /// </para>
    /// </summary>
    private Task ForgetAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                await _pictures.EraseAsync(plan.FundraisersNamed, plan.UpdatesNamed, cancellationToken);

                var now = _clock.UtcNow;

                plan.AccountsNamed.ForEach(account => account.ForgetHolder(MemberProfile.ErasedDisplayName, now));
                plan.DonationsWithWords.ForEach(donation => donation.ForgetMessage(now));
                plan.ContributionsWithWords.ForEach(contribution => contribution.ForgetMessage(now));
                plan.WithdrawalsNaming.ForEach(withdrawal => withdrawal.ForgetDestination(now));
                plan.AdsWithWords.ForEach(ad => ad.ForgetWords());

                plan.FundraisersNamed.ForEach(
                    fundraiser => fundraiser.ForgetOrganizer(MemberProfile.ErasedDisplayName, now));
                plan.UpdatesNamed.ForEach(update => update.ForgetAuthor(MemberProfile.ErasedDisplayName, now));
                plan.CausesNamed.ForEach(cause => cause.ForgetOrganizer(MemberProfile.ErasedDisplayName, now));
            },
            cancellationToken);

    /// <summary>The last phase: what was never money, and what nothing hangs off.</summary>
    private Task RemoveAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                await _pictures.EraseAsync(plan.FundraisersUnpublished, [], cancellationToken);

                _dbContext.Set<PayoutDestination>().RemoveRange(plan.DestinationsUnused);
                _dbContext.Set<RewardAccount>().RemoveRange(plan.Points);
                _dbContext.Set<RewardGrantRequest>().RemoveRange(plan.PointRequests);
                _dbContext.Set<CommunityContribution>().RemoveRange(plan.Pledges);
                _dbContext.Set<Campaign>().RemoveRange(plan.FundraisersUnpublished);
                _dbContext.Set<AdCampaign>().RemoveRange(plan.AdsUnpaid);
            },
            cancellationToken);

    // ── What there is ────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(Guid member, bool tracking, CancellationToken cancellationToken)
    {
        var wallets = await Read<Wallet>(tracking)
            .Where(wallet => wallet.OwnerId == member)
            .ToListAsync(cancellationToken);
        var walletIds = wallets.Select(wallet => wallet.Id).ToList();
        var accounts = await Read<FinancialAccount>(tracking)
            .Where(account => account.OwnerId == member)
            .ToListAsync(cancellationToken);

        // Under review means untouched: whoever froze it still has to decide, and closing it would write over why.
        var frozen = wallets.Where(wallet => wallet.Status == WalletStatus.Frozen).ToList();
        var frozenIds = frozen.Select(wallet => wallet.Id).ToHashSet();
        var open = wallets
            .Where(wallet => wallet.Status is WalletStatus.Pending or WalletStatus.Active)
            .ToList();
        var unsettled = open.Count(wallet => LeftOnceCreditIsReturned(wallet) > 0);

        var credit = await Read<CreditGrant>(tracking)
            .Where(grant => grant.OwnerId == member)
            .ToListAsync(cancellationToken);
        var creditRequests = await Read<CreditGrantRequest>(tracking)
            .Where(request => request.MemberUserId == member)
            .ToListAsync(cancellationToken);

        var subscriptions = await Read<Subscription>(tracking)
            .Where(subscription => subscription.SubscriberUserId == member)
            .ToListAsync(cancellationToken);
        var schedules = await Read<RecurringDonation>(tracking)
            .Where(schedule => schedule.DonorUserId == member)
            .ToListAsync(cancellationToken);
        var placements = await Read<Placement>(tracking)
            .Where(placement => placement.PurchasedByUserId == member)
            .ToListAsync(cancellationToken);
        var ads = await Read<AdCampaign>(tracking)
            .Where(ad => ad.OwnerUserId == member)
            .ToListAsync(cancellationToken);

        var donations = await Read<Donation>(tracking)
            .GivenBy(_dbContext, member)
            .ToListAsync(cancellationToken);
        var contributions = await Read<CommunityContribution>(tracking)
            .GivenBy(_dbContext, member)
            .ToListAsync(cancellationToken);

        var fundraisers = await Read<Campaign>(tracking)
            .AsSplitQuery()
            .Where(fundraiser => fundraiser.OrganizerUserId == member)
            .ToListAsync(cancellationToken);
        var published = fundraisers.Where(fundraiser => IsTheirs(fundraiser) && WasPublished(fundraiser)).ToList();
        var publishedIds = published.Select(fundraiser => fundraiser.Id).ToList();
        var causeIds = published.Select(fundraiser => fundraiser.CauseId).OfType<DonationCauseId>().ToList();
        var causes = await Read<DonationCause>(tracking)
            .Where(cause => causeIds.Contains(cause.Id))
            .ToListAsync(cancellationToken);
        var updates = await Read<CampaignUpdate>(tracking)
            .Where(update => publishedIds.Contains(update.CampaignId))
            .ToListAsync(cancellationToken);

        var withdrawals = await Read<Withdrawal>(tracking)
            .Where(withdrawal => withdrawal.RequestedByUserId == member)
            .ToListAsync(cancellationToken);
        var destinations = await Read<PayoutDestination>(tracking)
            .Where(destination => destination.OwnerUserId == member)
            .ToListAsync(cancellationToken);
        var destinationIds = destinations.Select(destination => destination.Id).ToList();
        var awaited = (await Read<Withdrawal>(tracking: false)
                .Where(withdrawal => destinationIds.Contains(withdrawal.DestinationId)
                    && (withdrawal.Status == WithdrawalStatus.Requested
                        || withdrawal.Status == WithdrawalStatus.Processing))
                .Select(withdrawal => withdrawal.DestinationId)
                .ToListAsync(cancellationToken))
            .ToHashSet();

        return new Plan
        {
            Accounts = accounts,
            AccountsNamed = [.. accounts.Where(account => account.NamesHolder(MemberProfile.ErasedDisplayName))],

            WalletsClosing = open,
            WalletsUnsettled = unsettled,
            WalletsUnderReview = frozen.Count,
            WalletsSettled = wallets.Count - frozen.Count - unsettled,
            CreditUnspent = [.. open.Where(wallet => CreditIn(wallet) > 0)],
            Grants = credit.Count,
            GrantsAlive = [.. credit.Where(grant => grant.IsLive && !frozenIds.Contains(grant.WalletId))],
            CreditRequests = creditRequests.Count,
            CreditRequestsOpen = [.. creditRequests.Where(request => request.IsPending)],

            StatementLines = await Read<LedgerEntry>(tracking: false)
                .CountAsync(entry => walletIds.Contains(entry.WalletId), cancellationToken),
            StatementNamesAnAddress = await StatementNamesAnAddressAsync(walletIds, cancellationToken),

            Payments = await Read<PaymentIntent>(tracking: false)
                .CountAsync(payment => payment.PayerUserId == member, cancellationToken),
            PaymentsReceived = await Read<PaymentIntent>(tracking: false)
                .CountAsync(
                    payment => payment.PayeeOwnerId == member && payment.PayeeOwnerType == FinancialAccountType.Personal,
                    cancellationToken),
            Invoices = await Read<Invoice>(tracking: false)
                .CountAsync(invoice => invoice.OwnerUserId == member, cancellationToken),
            RefundRequests = await Read<RefundRequest>(tracking: false)
                .CountAsync(request => request.RequestedByUserId == member, cancellationToken),
            Purchases = await Read<MonetizationPurchase>(tracking: false)
                .CountAsync(purchase => purchase.BuyerUserId == member, cancellationToken),
            Promotions = await Read<PromotionRedemption>(tracking: false)
                .CountAsync(redemption => redemption.RedeemedByUserId == member, cancellationToken),
            MembershipFees = await Read<MembershipPaymentBinding>(tracking: false)
                .CountAsync(fee => fee.PayerUserId == member, cancellationToken),
            Conversions = await Read<RewardConversion>(tracking: false)
                .CountAsync(conversion => conversion.MemberUserId == member, cancellationToken),

            Subscriptions = subscriptions.Count,
            SubscriptionsRunning = [.. subscriptions.Where(IsRunning)],
            Schedules = schedules.Count,
            SchedulesRunning = [.. schedules.Where(schedule => !schedule.IsTerminal)],
            Placements = placements.Count,
            PlacementsRenewing = [.. placements.Where(placement => placement.AutoRenewEnabled)],

            Ads = ads.Count(WasPaidFor),
            AdsRunning = [.. ads.Where(ad => WasPaidFor(ad) && !ad.IsTerminal)],
            AdsWithWords = [.. ads.Where(ad => WasPaidFor(ad) && ad.HoldsAdvertisersWords)],
            AdsUnpaid = [.. ads.Where(ad => !WasPaidFor(ad))],

            Donations = donations.Count,
            DonationsWithWords = [.. donations.Where(donation => donation.Message is not null)],
            Contributions = contributions.Count(contribution => contribution.IsMonetary),
            ContributionsWithWords =
                [.. contributions.Where(contribution => contribution.IsMonetary && contribution.Message is not null)],
            Pledges = [.. contributions.Where(contribution => !contribution.IsMonetary)],

            Fundraisers = published.Count,
            FundraisersOpen =
                [.. published.Where(fundraiser => CampaignTransitions.CanTransition(
                    fundraiser.Status, CampaignStatus.Closed))],
            FundraisersNamed =
                [.. published.Where(fundraiser => fundraiser.NamesOrganizer(MemberProfile.ErasedDisplayName))],
            FundraisersUnpublished =
                [.. fundraisers.Where(fundraiser => IsTheirs(fundraiser) && !WasPublished(fundraiser))],
            CausesOpen = [.. causes.Where(cause => cause.IsActive)],
            CausesNamed = [.. causes.Where(cause => cause.NamesOrganizer(MemberProfile.ErasedDisplayName))],
            Updates = updates.Count,
            UpdatesNamed = [.. updates.Where(update => update.NamesAuthor(MemberProfile.ErasedDisplayName))],
            OrganisationPosts = fundraisers.Count(fundraiser => !IsTheirs(fundraiser))
                + await Read<CampaignUpdate>(tracking: false)
                    .CountAsync(
                        update => update.AuthorUserId == member && !publishedIds.Contains(update.CampaignId),
                        cancellationToken),

            Withdrawals = withdrawals.Count,
            WithdrawalsNaming = [.. withdrawals.Where(withdrawal => withdrawal.NamesItsOwner)],
            DestinationsInUse = destinations.Count(destination => awaited.Contains(destination.Id)),
            DestinationsUnused = [.. destinations.Where(destination => !awaited.Contains(destination.Id))],
            HasStripeAccount = destinations.Exists(IsWithStripe),

            Points = await Read<RewardAccount>(tracking)
                .AsSplitQuery()
                .Where(points => points.MemberUserId == member)
                .ToListAsync(cancellationToken),
            PointRequests = await Read<RewardGrantRequest>(tracking)
                .Where(request => request.MemberUserId == member)
                .ToListAsync(cancellationToken),

            StaffDecisions = await StaffDecisionsAsync(member, cancellationToken)
        };
    }

    /// <summary>
    /// What this member did about other people's money while they were staff. A figure in the receipt, and nothing
    /// is changed: it belongs to the record of the person it was about.
    /// </summary>
    private async Task<int> StaffDecisionsAsync(Guid member, CancellationToken cancellationToken) =>
        await Read<FinancialPolicy>(tracking: false)
            .CountAsync(policy => policy.PublishedByUserId == member, cancellationToken)
        + await Read<CreditGrant>(tracking: false)
            .CountAsync(grant => grant.OwnerId != member && grant.GrantedByUserId == member, cancellationToken)
        + await Read<CreditGrantRequest>(tracking: false)
            .CountAsync(
                request => request.MemberUserId != member
                    && (request.RequestedByUserId == member || request.DecidedByUserId == member),
                cancellationToken)
        + await Read<RefundRequest>(tracking: false)
            .CountAsync(
                request => request.RequestedByUserId != member
                    && (request.DecidedByUserId == member || request.PreviousDecidedByUserId == member),
                cancellationToken)
        + await Read<PaymentIntent>(tracking: false)
            .Where(payment => payment.PayerUserId != member)
            .SelectMany(payment => payment.Refunds)
            .CountAsync(
                refund => refund.IssuedByUserId == member && refund.Reason != RefundReason.GivenBack, cancellationToken)
        + await Read<RewardAccount>(tracking: false)
            .Where(points => points.MemberUserId != member)
            .SelectMany(points => points.Entries)
            .CountAsync(
                entry => entry.GrantedByUserId == member || entry.ApprovedByUserId == member, cancellationToken)
        + await Read<RewardAccount>(tracking: false)
            .Where(points => points.MemberUserId != member)
            .SelectMany(points => points.HoldDecisions)
            .CountAsync(decision => decision.DecidedByUserId == member, cancellationToken)
        + await Read<RewardGrantRequest>(tracking: false)
            .CountAsync(
                request => request.MemberUserId != member
                    && (request.RequestedByUserId == member || request.DecidedByUserId == member),
                cancellationToken)
        + await Read<AdCampaign>(tracking: false)
            .CountAsync(ad => ad.OwnerUserId != member && ad.ReviewedByUserId == member, cancellationToken);

    /// <summary>
    /// Whether a line on their statement still holds an address a payout went to. None written since December 2026
    /// does, and one written before it can never be changed, so the receipt says so instead.
    /// </summary>
    private async Task<bool> StatementNamesAnAddressAsync(
        List<WalletId> wallets, CancellationToken cancellationToken) =>
        await Read<LedgerEntry>(tracking: false)
            .Where(entry => wallets.Contains(entry.WalletId))
            .AnyAsync(
                entry => EF.Functions.Like(entry.Audit.Reason, "%@%")
                    || _dbContext.Set<FinancialTransaction>().Any(
                        transaction => transaction.Id == entry.TransactionId
                            && EF.Functions.Like(transaction.Description, "%@%")),
                cancellationToken);

    /// <summary>Whether they run it themselves. One an organisation runs is the organisation's.</summary>
    private static bool IsTheirs(Campaign fundraiser) => fundraiser.OrganizationId is null;

    /// <summary>Whether anybody else ever saw it. Publishing is what gives a fundraiser its cause.</summary>
    private static bool WasPublished(Campaign fundraiser) =>
        fundraiser.CauseId is not null || fundraiser.PublishedAt is not null;

    /// <summary>
    /// Whether money ever stood behind it. A draft names no purchase, and ending one the ordinary way would record
    /// a budget nobody paid as owed back.
    /// </summary>
    private static bool WasPaidFor(AdCampaign ad) => ad.PurchaseId is not null;

    private static bool IsRunning(Subscription subscription) =>
        subscription.Status is not (SubscriptionStatus.Cancelled or SubscriptionStatus.Expired);

    private static bool IsWithStripe(PayoutDestination destination) =>
        string.Equals(destination.Provider, FinancialPrivacy.StripeProvider, StringComparison.OrdinalIgnoreCase);

    /// <summary>Credit the platform gave, and that they can still spend.</summary>
    private static long CreditIn(Wallet wallet) =>
        wallet.WalletType == WalletType.Promotional ? wallet.AvailableMinorUnits : 0;

    private static long LeftOnceCreditIsReturned(Wallet wallet) => Held(wallet) - CreditIn(wallet);

    private static long Held(Wallet wallet) =>
        wallet.AvailableMinorUnits + wallet.PendingMinorUnits + wallet.ReservedMinorUnits;

    private static bool HoldsNothing(Wallet wallet) => Held(wallet) == 0;

    /// <summary>
    /// Every row of one kind. Nothing in this module is soft-deletable, and the day something is, it counts.
    /// </summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Anonymized(FinancialPrivacy.HolderDataSet, plan.AccountsNamed.Count),
        Books(
            FinancialPrivacy.AccountDataSet,
            plan.Accounts.Count,
            first: "It closes, and money can no longer move in or out of it."),
        Deleted(FinancialPrivacy.UnspentCreditDataSet, plan.CreditUnspent.Count, FinancialPrivacy.UnspentCreditReason),
        Books(FinancialPrivacy.WalletsDataSet, plan.WalletsSettled),
        Unfinished(FinancialPrivacy.UnderReviewDataSet, plan.WalletsUnderReview, FinancialPrivacy.UnderReviewReason),
        Unfinished(FinancialPrivacy.UnsettledDataSet, plan.WalletsUnsettled, FinancialPrivacy.UnsettledReason),
        Books(
            FinancialPrivacy.StatementDataSet,
            plan.StatementLines,
            last: plan.StatementNamesAnAddress ? FinancialPrivacy.AddressInStatement : null),
        Books(FinancialPrivacy.PaymentsDataSet, plan.Payments),
        Books(FinancialPrivacy.PaymentsReceivedDataSet, plan.PaymentsReceived),
        Books(FinancialPrivacy.InvoicesDataSet, plan.Invoices),
        Books(FinancialPrivacy.RefundRequestsDataSet, plan.RefundRequests),
        Books(
            FinancialPrivacy.SubscriptionsDataSet,
            plan.Subscriptions,
            first: "They end with your account, and you are not charged again."),
        Books(FinancialPrivacy.PurchasesDataSet, plan.Purchases),
        Books(
            FinancialPrivacy.PlacementsDataSet,
            plan.Placements,
            first: "They run out and are not renewed."),
        Books(FinancialPrivacy.PromotionsDataSet, plan.Promotions),
        Books(FinancialPrivacy.MembershipFeesDataSet, plan.MembershipFees),
        Books(FinancialPrivacy.DonationsDataSet, plan.Donations),
        Books(
            FinancialPrivacy.RecurringDonationsDataSet,
            plan.Schedules,
            first: "They stop with your account, and you are not charged again."),
        Books(FinancialPrivacy.ContributionsDataSet, plan.Contributions),
        Anonymized(
            FinancialPrivacy.MessagesDataSet, plan.DonationsWithWords.Count + plan.ContributionsWithWords.Count),
        Deleted(FinancialPrivacy.PledgesDataSet, plan.Pledges.Count),
        Books(FinancialPrivacy.WithdrawalsDataSet, plan.Withdrawals),
        Anonymized(FinancialPrivacy.PayoutAddressesDataSet, plan.WithdrawalsNaming.Count),
        Deleted(
            FinancialPrivacy.DestinationsDataSet,
            plan.DestinationsUnused.Count,
            plan.HasStripeAccount ? FinancialPrivacy.StripeReason : null),
        Unfinished(
            FinancialPrivacy.DestinationsInUseDataSet,
            plan.DestinationsInUse,
            plan.HasStripeAccount
                ? $"{FinancialPrivacy.DestinationInUseReason} {FinancialPrivacy.StripeReason}"
                : FinancialPrivacy.DestinationInUseReason),
        Books(FinancialPrivacy.CreditDataSet, plan.Grants),
        Books(FinancialPrivacy.CreditRequestsDataSet, plan.CreditRequests),
        Deleted(FinancialPrivacy.PointsDataSet, plan.Points.Count, FinancialPrivacy.PointsReason),
        Deleted(FinancialPrivacy.PointRequestsDataSet, plan.PointRequests.Count),
        Books(FinancialPrivacy.ConversionsDataSet, plan.Conversions),
        Retained(FinancialPrivacy.FundraisersDataSet, plan.Fundraisers, FinancialPrivacy.FundraisersReason),
        Retained(FinancialPrivacy.FundraiserUpdatesDataSet, plan.Updates, FinancialPrivacy.FundraisersReason),
        Anonymized(
            FinancialPrivacy.OrganizerDataSet,
            plan.FundraisersNamed.Count + plan.CausesNamed.Count + plan.UpdatesNamed.Count),
        Deleted(FinancialPrivacy.UnpublishedFundraisersDataSet, plan.FundraisersUnpublished.Count),
        Retained(
            FinancialPrivacy.OrganisationFundraisersDataSet,
            plan.OrganisationPosts,
            FinancialPrivacy.OrganisationFundraisersReason),
        Books(
            FinancialPrivacy.AdsDataSet,
            plan.Ads,
            first: "They stop with your account."),
        Anonymized(FinancialPrivacy.AdWordsDataSet, plan.AdsWithWords.Count),
        Deleted(FinancialPrivacy.UnpaidAdsDataSet, plan.AdsUnpaid.Count),
        Retained(FinancialPrivacy.StaffDecisionsDataSet, plan.StaffDecisions, FinancialPrivacy.StaffDecisionsReason),
    ];

    private static ErasureResult Deleted(string dataSet, int count, string? reason = null) =>
        count == 0
            ? NothingHeld(dataSet)
            : new(FinancialPrivacy.Module, dataSet, ErasureOutcome.Deleted, count, reason);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        count == 0
            ? NothingHeld(dataSet)
            : new(FinancialPrivacy.Module, dataSet, ErasureOutcome.Anonymized, count);

    /// <summary>The record of money, which the law says to keep.</summary>
    private ErasureResult Books(string dataSet, int count, string? first = null, string? last = null) =>
        KeptUntil.FinancialPeriodEnds(_retention, FinancialPrivacy.Module, dataSet, count, first, last);

    /// <summary>
    /// Kept until somebody has decided, settled or paid out. Finance staff do, so this follows the row itself: when the
    /// erasure is run again it finds what has become of it.
    /// </summary>
    private static ErasureResult Unfinished(string dataSet, int count, string reason) =>
        KeptUntil.ReviewEnds(FinancialPrivacy.Module, dataSet, count, reason);

    /// <summary>Kept, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? NothingHeld(dataSet)
            : new(FinancialPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    private static ErasureResult NothingHeld(string dataSet) =>
        new(FinancialPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<FinancialAccount> Accounts { get; init; }

        /// <summary>The ones that still say who holds them.</summary>
        public required List<FinancialAccount> AccountsNamed { get; init; }

        /// <summary>Neither closed nor frozen. One that still holds something stays open all the same.</summary>
        public required List<Wallet> WalletsClosing { get; init; }

        public required int WalletsSettled { get; init; }

        public required int WalletsUnsettled { get; init; }

        public required int WalletsUnderReview { get; init; }

        /// <summary>Wallets holding credit the platform gave and can take back.</summary>
        public required List<Wallet> CreditUnspent { get; init; }

        public required int Grants { get; init; }

        public required List<CreditGrant> GrantsAlive { get; init; }

        public required int CreditRequests { get; init; }

        public required List<CreditGrantRequest> CreditRequestsOpen { get; init; }

        public required int StatementLines { get; init; }

        public required bool StatementNamesAnAddress { get; init; }

        public required int Payments { get; init; }

        public required int PaymentsReceived { get; init; }

        public required int Invoices { get; init; }

        public required int RefundRequests { get; init; }

        public required int Purchases { get; init; }

        public required int Promotions { get; init; }

        public required int MembershipFees { get; init; }

        public required int Conversions { get; init; }

        public required int Subscriptions { get; init; }

        public required List<Subscription> SubscriptionsRunning { get; init; }

        public required int Schedules { get; init; }

        public required List<RecurringDonation> SchedulesRunning { get; init; }

        public required int Placements { get; init; }

        public required List<Placement> PlacementsRenewing { get; init; }

        /// <summary>The ones money stood behind.</summary>
        public required int Ads { get; init; }

        public required List<AdCampaign> AdsRunning { get; init; }

        public required List<AdCampaign> AdsWithWords { get; init; }

        public required List<AdCampaign> AdsUnpaid { get; init; }

        public required int Donations { get; init; }

        public required List<Donation> DonationsWithWords { get; init; }

        /// <summary>What they gave to a fund in money. The rest are <see cref="Pledges"/>.</summary>
        public required int Contributions { get; init; }

        public required List<CommunityContribution> ContributionsWithWords { get; init; }

        public required List<CommunityContribution> Pledges { get; init; }

        /// <summary>Their own fundraisers that people could see and give to.</summary>
        public required int Fundraisers { get; init; }

        public required List<Campaign> FundraisersOpen { get; init; }

        public required List<Campaign> FundraisersNamed { get; init; }

        public required List<Campaign> FundraisersUnpublished { get; init; }

        public required List<DonationCause> CausesOpen { get; init; }

        public required List<DonationCause> CausesNamed { get; init; }

        public required int Updates { get; init; }

        public required List<CampaignUpdate> UpdatesNamed { get; init; }

        public required int OrganisationPosts { get; init; }

        public required int Withdrawals { get; init; }

        public required List<Withdrawal> WithdrawalsNaming { get; init; }

        /// <summary>A payout is being sent to these, and whoever sends it reads the address from here.</summary>
        public required int DestinationsInUse { get; init; }

        public required List<PayoutDestination> DestinationsUnused { get; init; }

        public required bool HasStripeAccount { get; init; }

        public required List<RewardAccount> Points { get; init; }

        public required List<RewardGrantRequest> PointRequests { get; init; }

        public required int StaffDecisions { get; init; }
    }
}

/// <summary>
/// Gives a member back everything about their money (22 Dec 2026, PR 6): what they hold, every line of every
/// statement, what they paid, gave, asked for and were given.
/// <para>
/// <b>Amounts are written as amounts.</b> A figure in minor units cannot be read without knowing how many of them
/// make one of the currency, and that is not the same for a pound and a CFA franc.
/// </para>
/// <para>
/// <b>Never what a payout is sent with.</b> The token a provider knows an account by is a key rather than a fact about
/// the member. Never another person either: a decision is given without whoever made it, and a fundraiser with what it
/// raised and not with who gave. Whether their points were held for review, and what staff wrote to each other, are
/// named as withheld, for everybody alike.
/// </para>
/// <para>
/// <b>Whatever an erasure clears is here</b>, so that nobody loses a word, a number or a picture they were not given
/// first.
/// </para>
/// </summary>
public sealed partial class FinancialDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public FinancialDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => FinancialPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var points = await Rows<RewardAccount>()
            .AsSplitQuery()
            .Where(account => account.MemberUserId == userId)
            .ToListAsync(cancellationToken);

        return
        [
            .. await MoneyAsync(userId, cancellationToken),
            .. await PaidAsync(userId, cancellationToken),
            .. await GivenAsync(userId, cancellationToken),
            .. await PaidOutAsync(userId, cancellationToken),
            Section(FinancialPrivacy.PointsDataSet, points.Select(Balance)),
            Section(
                FinancialPrivacy.PointsHistoryDataSet,
                points.SelectMany(account => account.Entries).OrderBy(entry => entry.OccurredAt).Select(Movement)),
            .. await RaisedAsync(userId, cancellationToken),
            ExportSection.Withheld(
                FinancialPrivacy.Module,
                FinancialPrivacy.RewardHoldsWithheldDataSet,
                FinancialPrivacy.RewardHoldsWithheldReason),
            ExportSection.Withheld(
                FinancialPrivacy.Module,
                FinancialPrivacy.StaffNotesWithheldDataSet,
                FinancialPrivacy.StaffNotesWithheldReason),
        ];
    }

    /// <summary>The account, its wallets, every line in them, and what the platform put there.</summary>
    private async Task<IReadOnlyList<ExportSection>> MoneyAsync(Guid userId, CancellationToken cancellationToken)
    {
        var accounts = await Rows<FinancialAccount>()
            .Where(account => account.OwnerId == userId)
            .ToListAsync(cancellationToken);
        var wallets = await Rows<Wallet>()
            .Where(wallet => wallet.OwnerId == userId)
            .OrderBy(wallet => wallet.CreatedAt)
            .ToListAsync(cancellationToken);
        var walletIds = wallets.Select(wallet => wallet.Id).ToList();
        var lines = await Rows<LedgerEntry>()
            .Where(entry => walletIds.Contains(entry.WalletId))
            .Join(
                Rows<FinancialTransaction>(),
                entry => entry.TransactionId,
                transaction => transaction.Id,
                (entry, transaction) => new { Entry = entry, transaction.TransactionType, transaction.Description })
            .ToListAsync(cancellationToken);
        var credit = await Rows<CreditGrant>()
            .Where(grant => grant.OwnerId == userId)
            .OrderBy(grant => grant.GrantedAt)
            .ToListAsync(cancellationToken);
        var requests = await Rows<CreditGrantRequest>()
            .Where(request => request.MemberUserId == userId)
            .OrderBy(request => request.RequestedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                FinancialPrivacy.AccountDataSet,
                accounts.Select(account => Record(
                    ("name", account.DisplayName),
                    ("type", account.AccountType.ToString()),
                    ("status", account.Status.ToString()),
                    ("restrictionReason", account.RestrictionReason),
                    ("currency", account.PrimaryCurrency),
                    ("country", account.CountryCode),
                    ("openedAt", account.CreatedAt)))),
            Section(
                FinancialPrivacy.WalletsDataSet,
                wallets.Select(wallet => Record(
                    ("walletId", wallet.Id.Value),
                    ("type", wallet.WalletType.ToString()),
                    ("status", wallet.Status.ToString()),
                    ("statusReason", wallet.StatusReason),
                    ("currency", wallet.Currency),
                    ("available", wallet.Available.Amount),
                    ("pending", wallet.Pending.Amount),
                    ("reserved", wallet.Reserved.Amount),
                    ("everReceived", wallet.LifetimeCredits.Amount),
                    ("everSpent", wallet.LifetimeDebits.Amount),
                    ("openedAt", wallet.CreatedAt)))),
            Section(
                FinancialPrivacy.StatementDataSet,
                lines
                    .OrderBy(line => walletIds.IndexOf(line.Entry.WalletId))
                    .ThenBy(line => line.Entry.Sequence)
                    .Select(line => Record(
                        ("walletId", line.Entry.WalletId.Value),
                        ("number", line.Entry.Sequence),
                        ("at", line.Entry.OccurredAt),
                        ("transaction", line.TransactionType.ToString()),
                        ("description", line.Description),
                        ("type", line.Entry.EntryType.ToString()),
                        ("direction", line.Entry.Direction.ToString()),
                        ("balance", line.Entry.Bucket.ToString()),
                        ("amount", line.Entry.Amount.Amount),
                        ("currency", line.Entry.Currency),
                        ("balanceAfter", AmountOf(
                            line.Entry.BalanceAfterMinorUnits, line.Entry.Currency, line.Entry.Exponent)),
                        ("reason", WithoutTheApprover(line.Entry.Audit.Reason)),
                        ("by", line.Entry.Audit.Actor.ActorType.ToString())))),
            Section(
                FinancialPrivacy.CreditDataSet,
                credit.Select(grant => Record(
                    ("kind", grant.Kind.ToString()),
                    ("amount", grant.Amount.Amount),
                    ("currency", grant.Currency),
                    ("reason", grant.Reason),
                    ("isExpired", grant.IsExpired),
                    ("isWithdrawn", grant.IsRevoked),
                    ("grantedAt", grant.GrantedAt),
                    ("expiresAt", grant.ExpiresAt)))),
            Section(
                FinancialPrivacy.CreditRequestsDataSet,
                requests.Select(request => Record(
                    ("kind", request.Kind.ToString()),
                    ("amount", request.Amount.Amount),
                    ("currency", request.Currency),
                    ("status", request.Status.ToString()),
                    ("requestedAt", request.RequestedAt),
                    ("decidedAt", request.DecidedAt)))),
        ];
    }

    /// <summary>What they paid for, and what they asked back.</summary>
    private async Task<IReadOnlyList<ExportSection>> PaidAsync(Guid userId, CancellationToken cancellationToken)
    {
        var payments = await Rows<PaymentIntent>()
            .AsSplitQuery()
            .Where(payment => payment.PayerUserId == userId)
            .OrderBy(payment => payment.CreatedAt)
            .ToListAsync(cancellationToken);
        var received = await Rows<PaymentIntent>()
            .AsSplitQuery()
            .Where(payment => payment.PayeeOwnerId == userId && payment.PayeeOwnerType == FinancialAccountType.Personal)
            .OrderBy(payment => payment.CreatedAt)
            .ToListAsync(cancellationToken);
        var invoices = await Rows<Invoice>()
            .Where(invoice => invoice.OwnerUserId == userId)
            .OrderBy(invoice => invoice.IssuedAt)
            .ToListAsync(cancellationToken);
        var refunds = await Rows<RefundRequest>()
            .Where(request => request.RequestedByUserId == userId)
            .OrderBy(request => request.RequestedAt)
            .ToListAsync(cancellationToken);
        var subscriptions = await Rows<Subscription>()
            .Where(subscription => subscription.SubscriberUserId == userId)
            .OrderBy(subscription => subscription.CreatedAt)
            .ToListAsync(cancellationToken);
        var purchases = await Rows<MonetizationPurchase>()
            .Where(purchase => purchase.BuyerUserId == userId)
            .OrderBy(purchase => purchase.CreatedAt)
            .ToListAsync(cancellationToken);
        var placements = await Rows<Placement>()
            .Where(placement => placement.PurchasedByUserId == userId)
            .OrderBy(placement => placement.CreatedAt)
            .ToListAsync(cancellationToken);
        var promotions = await Rows<PromotionRedemption>()
            .Where(redemption => redemption.RedeemedByUserId == userId)
            .OrderBy(redemption => redemption.RedeemedAt)
            .ToListAsync(cancellationToken);
        var fees = await Rows<MembershipPaymentBinding>()
            .Where(fee => fee.PayerUserId == userId)
            .OrderBy(fee => fee.SettledAt)
            .ToListAsync(cancellationToken);
        var ads = await Rows<AdCampaign>()
            .Where(ad => ad.OwnerUserId == userId)
            .OrderBy(ad => ad.CreatedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(FinancialPrivacy.PaymentsDataSet, payments.Select(Payment)),
            Section(FinancialPrivacy.PaymentsReceivedDataSet, received.Select(Received)),
            Section(
                FinancialPrivacy.InvoicesDataSet,
                invoices.Select(invoice => Record(
                    ("number", invoice.Number),
                    ("for", invoice.SourceKind.ToString()),
                    ("description", invoice.Description),
                    ("listPrice", invoice.ListPrice.Amount),
                    ("discount", invoice.Discount.Amount),
                    ("total", invoice.Total.Amount),
                    ("currency", invoice.Currency),
                    ("promotionCode", invoice.PromotionCode),
                    ("periodStart", invoice.PeriodStart),
                    ("periodEnd", invoice.PeriodEnd),
                    ("paidAt", invoice.PaidAt),
                    ("issuedAt", invoice.IssuedAt)))),
            Section(
                FinancialPrivacy.RefundRequestsDataSet,
                refunds.Select(request => Record(
                    ("paymentId", request.PaymentIntentId.Value),
                    ("amount", request.Amount.Amount),
                    ("currency", request.Currency),
                    ("reason", request.Reason.ToString()),
                    ("note", request.Note),
                    ("status", request.Status.ToString()),
                    ("answer", request.DecisionNote),
                    ("requestedAt", request.RequestedAt),
                    ("decidedAt", request.DecidedAt)))),
            Section(
                FinancialPrivacy.SubscriptionsDataSet,
                subscriptions.Select(subscription => Record(
                    ("plan", subscription.PlanCode),
                    ("tier", subscription.Tier.ToString()),
                    ("billed", subscription.Interval.ToString()),
                    ("status", subscription.Status.ToString()),
                    ("periodStart", subscription.CurrentPeriod.StartsAt),
                    ("periodEnd", subscription.CurrentPeriod.EndsAt),
                    ("trialEndsAt", subscription.TrialEndsAt),
                    ("endsWithPeriod", subscription.CancelAtPeriodEnd),
                    ("renewals", subscription.RenewalCount),
                    ("includes", subscription.EntitlementKeys),
                    ("endReason", subscription.EndReason),
                    ("startedAt", subscription.CreatedAt),
                    ("endedAt", subscription.EndedAt)))),
            Section(
                FinancialPrivacy.PurchasesDataSet,
                purchases.Select(purchase => Record(
                    ("product", purchase.ProductCode),
                    ("category", purchase.Category.ToString()),
                    ("subject", purchase.Subject.SubjectType.ToString()),
                    ("subjectId", purchase.Subject.SubjectId),
                    ("status", purchase.Status.ToString()),
                    ("listPrice", purchase.ListPrice.Amount),
                    ("discount", purchase.Discount.Amount),
                    ("paid", purchase.Paid.Amount),
                    ("currency", purchase.Currency),
                    ("promotionCode", purchase.PromotionCode),
                    ("failureReason", purchase.FailureReason),
                    ("startedAt", purchase.CreatedAt),
                    ("completedAt", purchase.CompletedAt)))),
            Section(
                FinancialPrivacy.PlacementsDataSet,
                placements.Select(placement => Record(
                    ("product", placement.ProductCode),
                    ("kind", placement.Kind.ToString()),
                    ("subject", placement.Subject.SubjectType.ToString()),
                    ("subjectId", placement.Subject.SubjectId),
                    ("status", placement.Status.ToString()),
                    ("renewsItself", placement.AutoRenewEnabled),
                    ("country", placement.CountryCode),
                    ("startsAt", placement.Window.StartsAt),
                    ("endsAt", placement.Window.EndsAt),
                    ("endedAt", placement.EndedAt)))),
            Section(
                FinancialPrivacy.PromotionsDataSet,
                promotions.Select(redemption => Record(
                    ("code", redemption.PromotionCode),
                    ("product", redemption.ProductCode),
                    ("discount", redemption.Discount.Amount),
                    ("currency", redemption.Currency),
                    ("redeemedAt", redemption.RedeemedAt)))),
            Section(
                FinancialPrivacy.MembershipFeesDataSet,
                fees.Select(fee => Record(
                    ("membershipId", fee.MembershipId),
                    ("organisationId", fee.OrganizationId),
                    ("paymentId", fee.PaymentIntentId.Value),
                    ("amount", fee.Amount.Amount),
                    ("currency", fee.Currency),
                    ("paidAt", fee.SettledAt)))),
            Section(FinancialPrivacy.AdsDataSet, ads.Select(Ad)),
        ];
    }

    /// <summary>
    /// What they gave. An anonymous gift is here too: nobody else may learn who gave it, and the person who did is
    /// not somebody else.
    /// </summary>
    private async Task<IReadOnlyList<ExportSection>> GivenAsync(Guid userId, CancellationToken cancellationToken)
    {
        var donations = await Rows<Donation>()
            .GivenBy(_dbContext, userId)
            .OrderBy(donation => donation.CreatedAt)
            .ToListAsync(cancellationToken);
        var schedules = await Rows<RecurringDonation>()
            .Where(schedule => schedule.DonorUserId == userId)
            .OrderBy(schedule => schedule.CreatedAt)
            .ToListAsync(cancellationToken);
        var contributions = await Rows<CommunityContribution>()
            .GivenBy(_dbContext, userId)
            .OrderBy(contribution => contribution.CreatedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                FinancialPrivacy.DonationsDataSet,
                donations.Select(donation => Record(
                    ("cause", donation.CauseCode),
                    ("amount", donation.Amount.Amount),
                    ("currency", donation.Currency),
                    ("status", donation.Status.ToString()),
                    ("isAnonymous", donation.IsAnonymous),
                    ("message", donation.Message),
                    ("receipt", donation.ReceiptReference),
                    ("everyMonths", donation.RecurringIntervalMonths),
                    ("failureReason", donation.FailureReason),
                    ("givenAt", donation.CreatedAt),
                    ("completedAt", donation.CompletedAt)))),
            Section(
                FinancialPrivacy.RecurringDonationsDataSet,
                schedules.Select(schedule => Record(
                    ("cause", schedule.CauseCode),
                    ("amount", schedule.Amount.Amount),
                    ("currency", schedule.Currency),
                    ("everyMonths", schedule.IntervalMonths),
                    ("status", schedule.Status.ToString()),
                    ("timesGiven", schedule.ChargeCount),
                    ("nextAt", schedule.NextChargeAt),
                    ("lastAt", schedule.LastChargeAt),
                    ("lastProblem", schedule.LastFailureReason),
                    ("startedAt", schedule.CreatedAt),
                    ("cancelledAt", schedule.CancelledAt)))),
            Section(
                FinancialPrivacy.ContributionsDataSet,
                contributions.Where(contribution => contribution.IsMonetary).Select(contribution => Record(
                    ("fund", contribution.FundCode),
                    ("amount", contribution.Amount?.Amount),
                    ("currency", contribution.Currency),
                    ("status", contribution.Status.ToString()),
                    ("isAnonymous", contribution.IsAnonymous),
                    ("message", contribution.Message),
                    ("receipt", contribution.ReceiptReference),
                    ("givenAt", contribution.CreatedAt),
                    ("completedAt", contribution.CompletedAt)))),
            Section(
                FinancialPrivacy.PledgesDataSet,
                contributions.Where(contribution => !contribution.IsMonetary).Select(contribution => Record(
                    ("fund", contribution.FundCode),
                    ("kind", contribution.Kind.ToString()),
                    ("quantity", contribution.PledgeQuantity),
                    ("unit", contribution.PledgeUnit),
                    ("description", contribution.PledgeDescription),
                    ("status", contribution.Status.ToString()),
                    ("isAnonymous", contribution.IsAnonymous),
                    ("message", contribution.Message),
                    ("receipt", contribution.ReceiptReference),
                    ("pledgedAt", contribution.CreatedAt)))),
        ];
    }

    /// <summary>What was paid out to them, where to, and what points turned into.</summary>
    private async Task<IReadOnlyList<ExportSection>> PaidOutAsync(Guid userId, CancellationToken cancellationToken)
    {
        var withdrawals = await Rows<Withdrawal>()
            .Where(withdrawal => withdrawal.RequestedByUserId == userId)
            .OrderBy(withdrawal => withdrawal.RequestedAt)
            .ToListAsync(cancellationToken);
        var destinations = await Rows<PayoutDestination>()
            .Where(destination => destination.OwnerUserId == userId)
            .OrderBy(destination => destination.CreatedAt)
            .ToListAsync(cancellationToken);
        var conversions = await Rows<RewardConversion>()
            .Where(conversion => conversion.MemberUserId == userId)
            .OrderBy(conversion => conversion.ConvertedAt)
            .ToListAsync(cancellationToken);
        var requests = await Rows<RewardGrantRequest>()
            .Where(request => request.MemberUserId == userId)
            .OrderBy(request => request.RequestedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                FinancialPrivacy.WithdrawalsDataSet,
                withdrawals.Select(withdrawal => Record(
                    ("to", withdrawal.DestinationLabel),
                    ("amount", withdrawal.Gross.Amount),
                    ("fee", withdrawal.Fee.Amount),
                    ("received", withdrawal.Net.Amount),
                    ("currency", withdrawal.Currency),
                    ("status", withdrawal.Status.ToString()),
                    ("paidBy", withdrawal.SettlementProvider),
                    ("reference", withdrawal.SettlementReference),
                    ("problem", withdrawal.FailureMessage),
                    ("requestedAt", withdrawal.RequestedAt),
                    ("completedAt", withdrawal.CompletedAt)))),
            Section(
                FinancialPrivacy.DestinationsDataSet,
                destinations.Select(destination => Record(
                    ("label", destination.Label),
                    ("kind", destination.Kind.ToString()),
                    ("provider", destination.Provider),
                    ("currency", destination.Currency),
                    ("country", destination.CountryCode),
                    ("isVerified", destination.IsVerified),
                    ("addedAt", destination.CreatedAt),
                    ("verifiedAt", destination.VerifiedAt),
                    ("removedAt", destination.RemovedAt)))),
            Section(
                FinancialPrivacy.ConversionsDataSet,
                conversions.Select(conversion => Record(
                    ("points", conversion.Points),
                    ("amount", conversion.Credited.Amount),
                    ("currency", conversion.Currency),
                    ("convertedAt", conversion.ConvertedAt),
                    ("availableAt", conversion.AvailableAt)))),
            Section(
                FinancialPrivacy.PointRequestsDataSet,
                requests.Select(request => Record(
                    ("points", request.Points),
                    ("for", request.Source),
                    ("status", request.Status.ToString()),
                    ("requestedAt", request.RequestedAt),
                    ("decidedAt", request.DecidedAt)))),
        ];
    }

    /// <summary>The fundraisers they opened, what each raised, and what they told its supporters.</summary>
    private async Task<IReadOnlyList<ExportSection>> RaisedAsync(Guid userId, CancellationToken cancellationToken)
    {
        var fundraisers = await Rows<Campaign>()
            .AsSplitQuery()
            .Where(fundraiser => fundraiser.OrganizerUserId == userId)
            .OrderBy(fundraiser => fundraiser.CreatedAt)
            .ToListAsync(cancellationToken);
        var causeIds = fundraisers.Select(fundraiser => fundraiser.CauseId).OfType<DonationCauseId>().ToList();
        var causes = await Rows<DonationCause>()
            .Where(cause => causeIds.Contains(cause.Id))
            .ToDictionaryAsync(cause => cause.Id, cancellationToken);
        var updates = await Rows<CampaignUpdate>()
            .Where(update => update.AuthorUserId == userId)
            .OrderBy(update => update.PublishedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(
                FinancialPrivacy.FundraisersDataSet,
                fundraisers.Select(fundraiser => Fundraiser(
                    fundraiser,
                    fundraiser.CauseId is { } causeId ? causes.GetValueOrDefault(causeId) : null))),
            Section(
                FinancialPrivacy.FundraiserUpdatesDataSet,
                updates.Select(update => Record(
                    ("fundraiserId", update.CampaignId.Value),
                    ("author", update.AuthorName),
                    ("title", update.Title),
                    ("text", update.Body),
                    ("pictures", update.Media),
                    ("isTakenDown", update.IsWithdrawn),
                    ("publishedAt", update.PublishedAt)))),
        ];
    }

    private static Dictionary<string, object?> Payment(PaymentIntent payment) =>
        Record(
            ("paymentId", payment.Id.Value),
            ("for", payment.Purpose.ToString()),
            ("description", payment.Description),
            ("method", payment.MethodKind.ToString()),
            ("provider", payment.GatewayProvider),
            ("amount", payment.Amount.Amount),
            ("taken", payment.Captured.Amount),
            ("refunded", payment.Refunded.Amount),
            ("currency", payment.Currency),
            ("status", payment.Status.ToString()),
            ("problem", payment.FailureMessage),
            ("refunds", payment.Refunds
                .OrderBy(refund => refund.IssuedAt)
                .Select(refund => Record(
                    ("amount", AmountOf(refund.AmountMinorUnits, payment.Currency, payment.Exponent)),
                    ("reason", refund.Reason.ToString()),
                    ("note", refund.Note),
                    ("status", refund.Status.ToString()),
                    ("issuedAt", refund.IssuedAt)))
                .ToList()),
            ("startedAt", payment.CreatedAt),
            ("takenAt", payment.CapturedAt));

    /// <summary>
    /// What another member paid them. Who that was is that member's, and so is what staff wrote to them about it.
    /// </summary>
    private static Dictionary<string, object?> Received(PaymentIntent payment) =>
        Record(
            ("paymentId", payment.Id.Value),
            ("description", payment.Description),
            ("amount", payment.Captured.Amount),
            ("givenBack", payment.Refunded.Amount),
            ("currency", payment.Currency),
            ("refunds", payment.Refunds
                .OrderBy(refund => refund.IssuedAt)
                .Select(refund => Record(
                    ("amount", AmountOf(refund.AmountMinorUnits, payment.Currency, payment.Exponent)),
                    ("reason", refund.Reason.ToString()),
                    ("note", refund.Reason == RefundReason.GivenBack ? refund.Note : null),
                    ("status", refund.Status.ToString()),
                    ("issuedAt", refund.IssuedAt)))
                .ToList()),
            ("receivedAt", payment.CapturedAt));

    private static Dictionary<string, object?> Ad(AdCampaign ad) =>
        Record(
            ("name", ad.Name),
            ("objective", ad.Objective.ToString()),
            ("status", ad.Status.ToString()),
            ("budget", ad.Budget.Amount),
            ("spent", ad.Spend.Amount),
            ("currency", ad.Currency),
            ("headline", ad.Headline),
            ("text", ad.Body),
            ("button", ad.CallToActionLabel),
            ("picture", ad.CreativeMediaId),
            ("countries", ad.Audience.CountryCodes.ToList()),
            ("towns", ad.Audience.TownNames.ToList()),
            ("interests", ad.Audience.Interests.ToList()),
            ("categories", ad.Audience.Categories.ToList()),
            ("startsAt", ad.Schedule.StartsAt),
            ("endsAt", ad.Schedule.EndsAt),
            ("review", ad.ReviewDecision.ToString()),
            ("reviewNote", ad.ReviewNote),
            ("appeal", ad.AppealNote),
            ("createdAt", ad.CreatedAt),
            ("submittedAt", ad.SubmittedAt),
            ("endedAt", ad.EndedAt),
            ("endReason", ad.EndReason));

    private static Dictionary<string, object?> Balance(RewardAccount account) =>
        Record(
            ("points", account.Balance),
            ("pending", account.PendingBalance),
            ("everEarned", account.LifetimeEarned),
            ("everConverted", account.LifetimeConverted),
            ("everSpent", account.LifetimeSpent),
            ("everTakenBack", account.LifetimeReversed),
            ("since", account.CreatedAt));

    /// <summary>One movement of points, as their own history shows it: not who granted or approved it.</summary>
    private static Dictionary<string, object?> Movement(RewardEntry entry) =>
        Record(
            ("points", entry.Points),
            ("for", entry.Source),
            ("isConversion", entry.IsConversion),
            ("isSpend", entry.IsSpend),
            ("isTakenBack", entry.IsReversal),
            ("at", entry.OccurredAt),
            ("availableAt", entry.VestsAt));

    /// <summary>
    /// One they opened. Who it was for is given unless that is another member, and the numbers on it unless an
    /// organisation runs it: those are of whoever speaks for the organisation.
    /// </summary>
    private static Dictionary<string, object?> Fundraiser(Campaign fundraiser, DonationCause? cause) =>
        Record(
            ("fundraiserId", fundraiser.Id.Value),
            ("organisationId", fundraiser.OrganizationId),
            ("organiser", fundraiser.OrganizerName),
            ("contactPhone", fundraiser.OrganizationId is null ? cause?.ContactPhone : null),
            ("contactWhatsApp", fundraiser.OrganizationId is null ? cause?.ContactWhatsapp : null),
            ("title", fundraiser.Title),
            ("summary", fundraiser.Summary),
            ("story", fundraiser.Story),
            ("category", fundraiser.Category.ToString()),
            ("urgency", fundraiser.Urgency.ToString()),
            ("raisedFor", fundraiser.BeneficiaryType.ToString()),
            ("raisedForName", fundraiser.BeneficiaryType == BeneficiaryType.Member && !fundraiser.RaisedForItsOrganizer
                ? null
                : fundraiser.BeneficiaryName),
            ("pictures", new[] { fundraiser.CoverImageReference, cause?.MediaReference }
                .OfType<string>()
                .Concat(fundraiser.GalleryReferences)
                .Distinct(StringComparer.Ordinal)
                .ToList()),
            ("country", fundraiser.CountryCode),
            ("place", fundraiser.LocationLabel),
            ("status", fundraiser.Status.ToString()),
            ("reviewNote", fundraiser.ReviewNote),
            ("target", fundraiser.Target?.Amount),
            ("raised", cause?.Raised.Amount),
            ("supporters", cause?.SupporterCount),
            ("currency", fundraiser.Currency),
            ("milestones", fundraiser.Milestones
                .Select(milestone => Record(
                    ("label", milestone.Label),
                    ("target", AmountOf(milestone.TargetMinorUnits, fundraiser.Currency, fundraiser.Exponent)),
                    ("reachedAt", milestone.ReachedAt)))
                .ToList()),
            ("spending", fundraiser.FundUsage
                .Select(line => Record(
                    ("label", line.Label),
                    ("planned", AmountOf(line.AllocatedMinorUnits, fundraiser.Currency, fundraiser.Exponent)),
                    ("spent", line.SpentMinorUnits is { } spent
                        ? AmountOf(spent, fundraiser.Currency, fundraiser.Exponent)
                        : null),
                    ("note", line.Note)))
                .ToList()),
            ("deadline", fundraiser.Deadline),
            ("createdAt", fundraiser.CreatedAt),
            ("publishedAt", fundraiser.PublishedAt),
            ("closedAt", fundraiser.ClosedAt));

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    private static decimal? AmountOf(long minorUnits, string currency, int exponent) =>
        Money.FromMinorUnits(Math.Max(0, minorUnits), currency, exponent).Amount;

    /// <summary>
    /// Why a line was written, without the member of staff who agreed to it. Credit two people had to agree on says
    /// who the second was, by their identifier.
    /// </summary>
    private static string WithoutTheApprover(string reason) => Approver().Replace(reason, string.Empty);

    [GeneratedRegex(@"\s*\(approved by [^)]*\)", RegexOptions.CultureInvariant)]
    private static partial Regex Approver();

    private static ExportSection Section(string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(FinancialPrivacy.Module, dataSet, [.. records]);

    private static Dictionary<string, object?> Record(params (string Key, object? Value)[] fields) =>
        fields.ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
}
