using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Application.Operations;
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
using Diaspora.Modules.Financial.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach a member's money — 22 Dec 2026, PR 6.
/// <para>
/// The books stay whole and stop naming anybody. What was still running ends, so that nobody is charged for an
/// account that is gone; credit the platform gave goes back in one posting; the wallets and the account close, and
/// nothing that arrives later opens them again. What was never money goes.
/// </para>
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class FinancialPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Financial";
    private const string Root = "/api/v1/financial";
    private const string Fundraisers = "/api/v1/communities/campaigns";
    private const string Ended = "The account was deleted.";
    private const string Nobody = "Deleted member";
    private const string Email = "ama.mensah@example.com";
    private const string Token = "acct_MadeUpForThisTest";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Two people on the staff. A download that names either of them is caught by it.</summary>
    private static readonly Guid Granter = Guid.NewGuid();

    private static readonly Guid Approver = Guid.NewGuid();

    private static int _numbers;

    public FinancialPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_record_ends_the_way_the_receipt_says_and_a_second_run_finds_only_what_is_kept()
    {
        var member = await PersonAsync();
        var neighbour = await PersonAsync();
        await EverythingAsync(member);
        await EverythingAsync(neighbour);
        await Factory.DrainOutboxAsync();

        var neighbours = await DownloadAsync(neighbour.Id);
        var footprint = await Factory.FootprintAsync(member.Id);
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)).Should().Equal(
            ("your name on your financial account", ErasureOutcome.Anonymized, 1),
            ("financial account", ErasureOutcome.Retained, 1),
            ("unspent platform credit", ErasureOutcome.Deleted, 1),
            ("wallets", ErasureOutcome.Retained, 4),
            ("wallets under review", ErasureOutcome.NothingHeld, 0),
            ("wallets that still hold money", ErasureOutcome.NothingHeld, 0),
            ("wallet statement", ErasureOutcome.Retained, 1),
            ("payments", ErasureOutcome.Retained, 2),
            ("payments from other members", ErasureOutcome.Retained, 1),
            ("invoices", ErasureOutcome.Retained, 1),
            ("refund requests", ErasureOutcome.Retained, 1),
            ("subscriptions", ErasureOutcome.Retained, 1),
            ("purchases", ErasureOutcome.Retained, 1),
            ("promoted placements", ErasureOutcome.Retained, 1),
            ("promotion codes you used", ErasureOutcome.Retained, 1),
            ("membership fees you paid", ErasureOutcome.Retained, 1),
            ("donations", ErasureOutcome.Retained, 2),
            ("recurring donations", ErasureOutcome.Retained, 1),
            ("community contributions", ErasureOutcome.Retained, 1),
            ("messages on your donations and contributions", ErasureOutcome.Anonymized, 3),
            ("pledges of goods, time or skills", ErasureOutcome.Deleted, 1),
            ("withdrawals", ErasureOutcome.Retained, 2),
            ("payout addresses on your withdrawals", ErasureOutcome.Anonymized, 1),
            ("payout destinations", ErasureOutcome.Deleted, 1),
            ("payout destinations money is on its way to", ErasureOutcome.Retained, 1),
            ("platform credit", ErasureOutcome.Retained, 1),
            ("requests to give you credit", ErasureOutcome.Retained, 1),
            ("reward points", ErasureOutcome.Deleted, 1),
            ("requests to give you points", ErasureOutcome.Deleted, 1),
            ("points you turned into money", ErasureOutcome.Retained, 1),
            ("fundraisers", ErasureOutcome.Retained, 1),
            ("updates on your fundraisers", ErasureOutcome.Retained, 1),
            ("your name, contact details and pictures on your fundraisers", ErasureOutcome.Anonymized, 3),
            ("fundraisers that were never published", ErasureOutcome.Deleted, 1),
            ("fundraisers and updates you posted for an organisation", ErasureOutcome.Retained, 2),
            ("ad campaigns", ErasureOutcome.Retained, 1),
            ("the words and pictures of your ads", ErasureOutcome.Anonymized, 1),
            ("ad campaigns that were never paid for", ErasureOutcome.Deleted, 1),
            ("decisions you made about other members' money", ErasureOutcome.NothingHeld, 0));

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");
        preview.Result("payments").Reason.Should().Be(await BooksReasonAsync());

        var receipt = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(receipt);

        // The one account outside this platform is theirs to close, and the receipt is where they read it.
        receipt.Result("payout destinations").Reason.Should().Be(
            "Your payout account with Stripe is yours, and we do not close it. Sign in to Stripe to close it.");

        // Deleted means deleted, whatever a filter would hide.
        (await Factory.ReadAsync(async db => new
        {
            Destinations = await db.Set<PayoutDestination>().IgnoreQueryFilters()
                .CountAsync(row => row.OwnerUserId == member.Id),
            Points = await db.Set<RewardAccount>().IgnoreQueryFilters()
                .CountAsync(row => row.MemberUserId == member.Id),
            PointRequests = await db.Set<RewardGrantRequest>().IgnoreQueryFilters()
                .CountAsync(row => row.MemberUserId == member.Id),
            Contributions = await db.Set<CommunityContribution>().IgnoreQueryFilters()
                .CountAsync(row => row.ContributorUserId == member.Id),
            Fundraisers = await db.Set<Campaign>().IgnoreQueryFilters()
                .CountAsync(row => row.OrganizerUserId == member.Id),
            Ads = await db.Set<AdCampaign>().IgnoreQueryFilters().CountAsync(row => row.OwnerUserId == member.Id)
        })).Should().Be(new
        {
            Destinations = 1,
            Points = 0,
            PointRequests = 0,
            Contributions = 1,
            Fundraisers = 2,
            Ads = 1
        }, "a payout is on its way, one gift was money, one fundraiser was given to and one is not theirs");

        // Nothing it announced wrote about them, and nobody else's records moved.
        await Factory.DrainOutboxAsync();
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);
        (await DownloadAsync(neighbour.Id)).Should().Be(neighbours);

        ShouldHoldOnlyWhatWasKept(await Factory.EraseModuleAsync(Module, member.Id), receipt);
        (await Factory.PreviewModuleAsync(Module, Guid.NewGuid())).ShouldHoldNothing();
        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    // ── What is still running ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task What_is_still_running_ends_and_a_month_later_nobody_is_charged()
    {
        var member = await PersonAsync();
        var neighbour = await PersonAsync();
        var organiser = await PersonAsync();
        var (_, cause) = await FundraiserAsync(organiser);

        // The same four things for each: a monthly gift, a plan whose month is over, a placement that renews itself,
        // and an advertisement that is running.
        await RunningAsync(member, cause);
        await RunningAsync(neighbour, cause);
        await CreditRequestAsync(member);

        await EraseAsync(member);

        var gift = await RowAsync<RecurringDonation>(row => row.DonorUserId == member.Id);
        gift.Status.Should().Be(RecurringDonationStatus.Cancelled);
        gift.NextChargeAt.Should().BeNull();
        var plan = await RowAsync<Subscription>(row => row.SubscriberUserId == member.Id);
        plan.Status.Should().Be(SubscriptionStatus.Cancelled, "it ends now, not when its month does");
        plan.EndReason.Should().Be(Ended);
        var placement = await RowAsync<Placement>(row => row.PurchasedByUserId == member.Id);
        placement.AutoRenewEnabled.Should().BeFalse();
        placement.Status.Should().Be(PlacementStatus.Active, "it was paid for, and it runs out by itself");
        var ad = await RowAsync<AdCampaign>(row => row.OwnerUserId == member.Id);
        ad.Status.Should().Be(AdCampaignStatus.Cancelled);
        ad.EndReason.Should().Be(Ended);
        var request = await RowAsync<CreditGrantRequest>(row => row.MemberUserId == member.Id);
        request.Status.Should().Be(CreditGrantRequestStatus.Withdrawn, "nobody is left for staff to decide it for");
        request.RequestedByUserId.Should().Be(Granter, "who asked is part of the record");

        // A month on, the same two passes charge the neighbour and touch nothing of theirs.
        var money = await MoneyAsync(member.Id);
        await Sweep<RecurringDonationSweep>().RunOnceAsync(DateTimeOffset.UtcNow.AddDays(35));
        await Sweep<SubscriptionRenewalSweep>().RunOnceAsync();

        (await RowAsync<RecurringDonation>(row => row.DonorUserId == neighbour.Id)).ChargeCount.Should().Be(1);
        (await RowAsync<Subscription>(row => row.SubscriberUserId == neighbour.Id)).Status
            .Should().Be(SubscriptionStatus.GracePeriod, "a paid plan waits for the member to pay again");

        (await MoneyAsync(member.Id)).Should().Be(money);
        (await RowAsync<RecurringDonation>(row => row.DonorUserId == member.Id)).Revision.Should().Be(gift.Revision);
        (await RowAsync<Subscription>(row => row.SubscriberUserId == member.Id)).Revision.Should().Be(plan.Revision);
    }

    // ── Credit, wallets and the account ──────────────────────────────────────────────────────

    [Fact]
    public async Task Credit_they_did_not_spend_goes_back_once_and_every_book_still_balances()
    {
        var member = await PersonAsync();
        await CreditAsync(member, 1_250);
        await CreditAsync(member, 500);
        await SpendCreditAsync(member, 300);

        var wallet = await WalletAsync(member, WalletType.Promotional);
        wallet.AvailableMinorUnits.Should().Be(1_450);
        var before = await BooksAsync();

        await EraseAsync(member);

        // Every line that was there is there still, word for word. One transaction is new, and only one.
        var after = await BooksAsync();
        after.Lines.Should().Contain(before.Lines);
        after.Transactions.Should().Contain(before.Transactions);
        var added = after.Transactions.Except(before.Transactions).Should().ContainSingle().Subject;
        added.Value.Should().Contain($"|erasure:credit:{wallet.Id.Value:N}|")
            .And.Contain("Unspent credit returned when the account was deleted");
        after.Lines.Except(before.Lines).Should().HaveCount(2, "one line takes it and one line gives it back");
        after.ShouldBalance();

        // The figures on each wallet are the figures its lines add up to.
        var platform = await PlatformWalletAsync(WalletType.Promotional);
        foreach (var id in (await WalletsAsync(member)).Select(row => row.Id).Append(platform.Id))
        {
            await FiguresShouldFollowTheLinesAsync(id);
        }

        var returned = await WalletAsync(member, WalletType.Promotional);
        returned.AvailableMinorUnits.Should().Be(0);
        returned.Status.Should().Be(WalletStatus.Closed);
        returned.StatusReason.Should().Be(Ended);
        (await RowsAsync<CreditGrant>(row => row.OwnerId == member.Id)).Should().HaveCount(2)
            .And.OnlyContain(grant => grant.IsRevoked && grant.GrantedByUserId == Granter);
        (await WalletsAsync(member)).Should().OnlyContain(row => row.Status == WalletStatus.Closed);
        (await AccountAsync(member)).Status.Should().Be(FinancialAccountStatus.Closed);

        await Factory.EraseModuleAsync(Module, member.Id);
        (await BooksAsync()).Should().BeEquivalentTo(after, "a second run finds the posting that is there");
    }

    [Fact]
    public async Task A_wallet_frozen_for_review_is_left_exactly_as_it_is()
    {
        var member = await PersonAsync();
        await CreditAsync(member, 900);
        await InScopeAsync(async services => (await services.GetRequiredService<DiasporaDbContext>().Set<Wallet>()
                .SingleAsync(row => row.OwnerId == member.Id
                    && row.WalletType == WalletType.Promotional && row.Currency == "GBP"))
            .Freeze("The same card paid for eleven accounts.", DateTimeOffset.UtcNow));
        var before = await BooksAsync();

        var receipt = await EraseAsync(member);

        receipt.Outcome("wallets under review").Should().Be((ErasureOutcome.Retained, 1));
        receipt.Result("wallets under review").Reason.Should().Be(
            "Frozen pending review, so it is kept as it is until somebody has decided.");
        receipt.Outcome("wallets").Should().Be((ErasureOutcome.Retained, 3));
        receipt.Outcome("unspent platform credit").Should().Be((ErasureOutcome.NothingHeld, 0));

        var frozen = await WalletAsync(member, WalletType.Promotional);
        frozen.Status.Should().Be(WalletStatus.Frozen);
        frozen.StatusReason.Should().Be("The same card paid for eleven accounts.");
        frozen.AvailableMinorUnits.Should().Be(900);
        (await RowAsync<CreditGrant>(row => row.OwnerId == member.Id)).IsLive.Should().BeTrue();
        (await BooksAsync()).Should().BeEquivalentTo(before);
        (await AccountAsync(member)).Status.Should().Be(
            FinancialAccountStatus.Closed, "the account is what tells everything else that they have gone");
    }

    [Fact]
    public async Task A_wallet_with_money_in_it_stays_open_until_somebody_has_settled_it()
    {
        var member = await PersonAsync();

        // A refund that landed after the wait began: their own money, which nobody may take.
        await PayInAsync(member, 500);
        var receipt = await EraseAsync(member);

        receipt.Outcome("wallets that still hold money").Should().Be((ErasureOutcome.Retained, 1));
        receipt.Result("wallets that still hold money").Reason.Should().Be(
            "There is still money in it, so it stays open until somebody has settled it.");
        receipt.Outcome("wallets").Should().Be((ErasureOutcome.Retained, 3));
        var open = await WalletAsync(member, WalletType.Primary);
        open.Status.Should().Be(WalletStatus.Active);
        open.AvailableMinorUnits.Should().Be(500);
        (await AccountAsync(member)).Status.Should().Be(FinancialAccountStatus.Closed);

        // Staff pay it out by hand; the next run closes it.
        await PayInAsync(member, -500);
        var again = await Factory.EraseModuleAsync(Module, member.Id);

        again.Outcome("wallets that still hold money").Should().Be((ErasureOutcome.NothingHeld, 0));
        again.Outcome("wallets").Should().Be((ErasureOutcome.Retained, 4));
        (await WalletAsync(member, WalletType.Primary)).Status.Should().Be(WalletStatus.Closed);
    }

    /// <summary>
    /// A wallet payment is returned to the wallet, and after an erasure there is none to return it to. A card payment
    /// goes back to the card, and an erasure is no reason to keep it.
    /// </summary>
    [Fact]
    public async Task Staff_are_told_why_a_payment_from_a_closed_wallet_cannot_be_returned_and_a_card_still_can()
    {
        var member = await PersonAsync();
        await PayInAsync(member, 700);
        var fromWallet = await BuyAsync(member, 7m, "Wallet");
        var fromCard = await BuyAsync(member, 9m, "Card");
        (await WalletAsync(member, WalletType.Primary)).AvailableMinorUnits.Should().Be(0);

        await EraseAsync(member);
        var before = await BooksAsync();
        await SignInAsRoleAsync("Admin");

        var refused = await RefundAsync(fromWallet);
        var answer = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, answer);
        using (var problem = JsonDocument.Parse(answer))
        {
            answer.Should().Contain("financial.wallet.closed");
            problem.RootElement.GetProperty("detail").GetString().Should().Be(
                "The wallet behind this payment is closed, so nothing was refunded. "
                + "A member's wallet is closed when their account is deleted.");
        }

        (await PaymentAsync(fromWallet)).Should().Match<PaymentIntent>(row =>
            row.RefundedMinorUnits == 0 && row.Refunds.Count == 0);
        (await BooksAsync()).Should().BeEquivalentTo(before, "nothing was sent and nothing was written");

        (await RefundAsync(fromCard)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PaymentAsync(fromCard)).RefundedMinorUnits.Should().Be(900);
        (await BooksAsync()).ShouldBalance();
    }

    // ── Late arrivals ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A registration and an approved check open an account, and points open another. Each can be delivered during an
    /// erasure and long after it, about somebody who had an account and about somebody who never did.
    /// </summary>
    [Fact]
    public async Task What_arrives_late_opens_no_account_no_wallet_and_no_points()
    {
        var had = await PersonAsync();
        var control = await PersonAsync();
        var late = new[] { had.Id, control.Id };

        // One whose registration is still waiting to be delivered when their account goes.
        var never = (await RegisterVerifiedMemberAsync()).Auth.User.Id;
        await Factory.EraseAccountAsync(never);

        // During: the thirty days are over, the module has run, and the account is still to be taken apart.
        await Factory.DeletionDueAtAsync(had.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.EraseModuleAsync(Module, had.Id);
        await Factory.PublishFactsAsync([.. late.SelectMany(LateFacts)]);
        await Factory.DrainOutboxAsync();
        await ShouldHoldAClosedAccountAndNothingElseAsync(had);

        // And after.
        await Factory.EraseAccountAsync(had.Id);
        await Factory.PublishFactsAsync([.. LateFacts(had.Id), .. LateFacts(never)]);
        await Factory.DrainOutboxAsync();
        await ShouldHoldAClosedAccountAndNothingElseAsync(had);

        (await Factory.ReadAsync(async db =>
            await db.Set<FinancialAccount>().IgnoreQueryFilters().CountAsync(row => row.OwnerId == never)
            + await db.Set<Wallet>().IgnoreQueryFilters().CountAsync(row => row.OwnerId == never)
            + await db.Set<RewardAccount>().IgnoreQueryFilters().CountAsync(row => row.MemberUserId == never)))
            .Should().Be(0, "they never had an account, and one is not opened for them now");

        // The same events do write for somebody who is still here, and none of them was refused for good.
        (await RowAsync<RewardAccount>(row => row.MemberUserId == control.Id)).LifetimeEarned.Should().BePositive();
        (await AccountAsync(control)).Status.Should().Be(FinancialAccountStatus.Restricted, "the last of them said so");
        (await Factory.UndeliveredAboutAsync(had.Id, never, control.Id)).Should().BeEmpty();
    }

    // ── Names, words and addresses ───────────────────────────────────────────────────────────

    /// <summary>
    /// An anonymous gift names nobody, and the member still wrote what it says. It is found by who paid, or by who was
    /// signed in when it was pledged.
    /// </summary>
    [Fact]
    public async Task What_says_who_they_were_goes_and_the_record_of_the_money_stays()
    {
        var member = await PersonAsync();
        var neighbour = await PersonAsync();
        var organiser = await PersonAsync();
        var (_, cause) = await FundraiserAsync(organiser);
        var fund = await FundAsync();

        var named = await GiveAsync(member, cause, 10m, "From Ama, with love.");
        var unnamed = await GiveAsync(member, cause, 20m, "You know who this is, cousin.", isAnonymous: true);
        var strangers = await GiveAsync(neighbour, cause, 30m, "For the children.", isAnonymous: true);
        await PledgeAsync(member, fund, "Blankets from Ama's shop", isAnonymous: true);
        await PledgeAsync(neighbour, fund, "Two sacks of rice", isAnonymous: true);
        await WithdrawalAsync(member, $"Paypal {Email}");
        await AdAsync(member, paid: true);

        (await AccountAsync(member)).DisplayName.Should().Be("Amara Okafor");
        var before = await BooksAsync();

        var receipt = await EraseAsync(member);

        (await AccountAsync(member)).DisplayName.Should().Be(Nobody);
        receipt.Outcome("donations").Should().Be((ErasureOutcome.Retained, 2));
        receipt.Outcome("messages on your donations and contributions").Should().Be((ErasureOutcome.Anonymized, 2));
        receipt.Outcome("pledges of goods, time or skills").Should().Be((ErasureOutcome.Deleted, 1));

        // The gifts stand, the amounts and receipts with them, and say nothing more than that.
        var gifts = await RowsAsync<Donation>(row =>
            row.Id == DonationId.From(named) || row.Id == DonationId.From(unnamed));
        gifts.Should().OnlyContain(row => row.Message == null && row.Status == GivingStatus.Completed);
        gifts.Sum(row => row.AmountMinorUnits).Should().Be(3_000);
        (await RowAsync<Donation>(row => row.Id == DonationId.From(strangers))).Message
            .Should().Be("For the children.");
        (await RowsAsync<CommunityContribution>(row => row.FundCode == fund)).Should().ContainSingle()
            .Which.PledgeDescription.Should().Be("Two sacks of rice");

        var withdrawal = await RowAsync<Withdrawal>(row => row.RequestedByUserId == member.Id);
        withdrawal.DestinationLabel.Should().Be("Paypal account");
        withdrawal.GrossMinorUnits.Should().Be(2_000);

        var ad = await RowAsync<AdCampaign>(row => row.OwnerUserId == member.Id);
        ad.Name.Should().Be("Deleted ad campaign");
        new[] { ad.Headline, ad.Body, ad.CallToActionLabel, ad.AppealNote }
            .Should().OnlyContain(words => words == null);
        ad.CreativeMediaId.Should().BeNull();
        ad.BudgetMinorUnits.Should().Be(5_000, "what it cost is the record");
        ad.ReviewedByUserId.Should().Be(Granter);

        (await BooksAsync()).Should().BeEquivalentTo(before);
    }

    /// <summary>
    /// Nobody loses a word, a number or a picture they were not given first. What an erasure empties or writes over is
    /// read from the rows themselves, so a field that is cleared one day and left out of the download is found here.
    /// </summary>
    [Fact]
    public async Task Whatever_is_cleared_was_in_the_download()
    {
        var member = await PersonAsync();
        await EverythingAsync(member);
        await FundraiserAsync(member);
        await AdAsync(member, paid: true, refused: true);
        await InScopeAsync(async services =>
        {
            var now = DateTimeOffset.UtcNow;
            var db = services.GetRequiredService<DiasporaDbContext>();
            (await db.Set<FinancialAccount>().SingleAsync(row => row.OwnerId == member.Id))
                .Restrict("Two cards in another name.", now);
            (await db.Set<Withdrawal>().SingleAsync(row =>
                    row.RequestedByUserId == member.Id && row.Status == WithdrawalStatus.Requested))
                .MarkFailed("receiver_unregistered", $"{Email} does not have an account.", now);
            foreach (var cause in await db.Set<Campaign>()
                .Where(row => row.OrganizerUserId == member.Id && row.OrganizationId == null && row.CauseId != null)
                .Join(db.Set<DonationCause>(), row => row.CauseId, cause => cause.Id, (_, cause) => cause)
                .ToListAsync())
            {
                cause.SetContact("+233201234567", "+233207654321", "GH", now);
            }
        });

        var download = (await Factory.ExportModuleAsync(Module, member.Id)).AllValues();
        var before = await WordsAsync();
        await EraseAsync(member);
        var after = await WordsAsync();

        var cleared = before
            .Where(word => word.Value.Length > 0 && after.TryGetValue(word.Key, out var left) && left != word.Value)
            .ToList();

        // Pictures are stored in one text and given one by one.
        cleared.Where(word => !download.Contains(word.Value)
                && !word.Value.Split(',').All(part => download.Contains(part)))
            .Should().BeEmpty("what is taken away was given first");
        cleared.Select(word => word.Key.Field).Distinct().Should().BeEquivalentTo(
            "FinancialAccount.DisplayName", "FinancialAccount.RestrictionReason",
            "Donation.Message", "CommunityContribution.Message",
            "Campaign.OrganizerName", "Campaign.BeneficiaryName", "Campaign.CoverImageReference", "Campaign.Gallery",
            "CampaignUpdate.AuthorName", "CampaignUpdate.MediaReferences",
            "DonationCause.OrganizerName", "DonationCause.ContactPhone", "DonationCause.ContactWhatsapp",
            "DonationCause.MediaReference",
            "Withdrawal.DestinationLabel", "Withdrawal.FailureMessage",
            "AdCampaign.Name", "AdCampaign.Headline", "AdCampaign.Body", "AdCampaign.CallToActionLabel",
            "AdCampaign.AppealNote", "AdCampaign.CreativeMediaId");
    }

    /// <summary>
    /// A line on a statement can never be corrected, so it says who paid the money out and not to whom, in the
    /// platform's own words and in those of a provider that refused.
    /// </summary>
    [Fact]
    public async Task A_statement_never_names_where_a_payout_went()
    {
        var member = await PersonAsync();
        await PayInAsync(member, 6_000);
        await WithdrawalAsync(member, $"Paypal {Email}", finished: false);
        await WithdrawalAsync(member, $"Paypal {Email}", finished: false);

        await InScopeAsync(async services =>
        {
            var processor = services.GetRequiredService<WithdrawalProcessor>();
            var both = await services.GetRequiredService<DiasporaDbContext>().Set<Withdrawal>()
                .Where(row => row.RequestedByUserId == member.Id)
                .ToListAsync();

            foreach (var withdrawal in both)
            {
                (await processor.HoldAsync(withdrawal)).IsSuccess.Should().BeTrue();
            }

            (await processor.ReleaseAsync(both[0], $"RECEIVER_UNREGISTERED: {Email} is not known.")).IsSuccess
                .Should().BeTrue();
            (await processor.PayOutAsync(both[1])).IsSuccess.Should().BeTrue();
            (await processor.ReverseAsync(both[1], $"{Email} did not collect it.")).IsSuccess.Should().BeTrue();
        });

        var lines = await StatementAsync(member);

        lines.Should().Contain(line => line.StartsWith("Withdrawal held: Paypal account", StringComparison.Ordinal))
            .And.Contain(line => line.StartsWith("Withdrawal paid: Paypal account", StringComparison.Ordinal))
            .And.Contain(line => line.StartsWith(
                "Withdrawal released: RECEIVER_UNREGISTERED: account is not known.", StringComparison.Ordinal))
            .And.Contain(line => line.StartsWith(
                "Withdrawal reversed: account did not collect it.", StringComparison.Ordinal));
        lines.Should().NotContain(line => line.Contains('@'));
    }

    /// <summary>
    /// A line written before the ledger stopped naming addresses cannot be changed, and the receipt says so to the
    /// members it is true of.
    /// </summary>
    [Fact]
    public async Task A_statement_that_still_names_an_address_says_so_on_the_receipt()
    {
        var member = await PersonAsync();
        var neighbour = await PersonAsync();
        await PayInAsync(member, 400, $"Withdrawal to Paypal {Email}");
        await PayInAsync(member, -400);
        await PayInAsync(neighbour, 400);

        (await Factory.PreviewModuleAsync(Module, member.Id)).Result("wallet statement").Reason.Should().Be(
            await BooksReasonAsync() + " Some lines written before December 2026 name the address a payout was sent "
            + "to, and a line cannot be changed.");
        (await Factory.PreviewModuleAsync(Module, neighbour.Id)).Result("wallet statement").Reason
            .Should().Be(await BooksReasonAsync());
    }

    // ── Fundraisers ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The pictures go with the name. Their files are the member's own uploads and are deleted with the account, so
    /// what stays may not point at them.
    /// </summary>
    [Fact]
    public async Task A_fundraiser_people_gave_to_closes_and_keeps_its_story_without_a_name_or_a_picture()
    {
        var member = await PersonAsync();
        var supporter = await PersonAsync();
        var (published, cause) = await FundraiserAsync(member);
        var (draft, _) = await FundraiserAsync(member, publish: false);
        var gift = await GiveAsync(supporter, cause, 10m, "For the roof.");
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Fundraisers}/{published}/updates",
            new
            {
                title = "The beams are up",
                body = "Two more weeks, then the tiles.",
                mediaReferences = new[] { "media:beams", "media:tiles" }
            },
            JsonOptions));
        await InScopeAsync(async services => (await services.GetRequiredService<DiasporaDbContext>()
                .Set<DonationCause>().SingleAsync(row => row.Code == cause))
            .SetContact("+233201234567", "+233201234567", "GH", DateTimeOffset.UtcNow));
        var forAGroup = await OrganisationFundraiserAsync(member);
        (await RowAsync<Campaign>(row => row.Id == CampaignId.From(published))).GalleryReferences.Should().HaveCount(2);
        (await RowAsync<DonationCause>(row => row.Code == cause)).MediaReference.Should().Be("media:cover");

        var receipt = await EraseAsync(member);

        // Its last step. Until the account is closed, everything of theirs is out of sight whatever became of it.
        await Factory.EraseAccountAsync(member.Id);

        receipt.Outcome("fundraisers").Should().Be((ErasureOutcome.Retained, 1));
        receipt.Result("fundraisers").Reason.Should().Be(
            "People gave to them, so they and their story stay, closed, and without your name or your pictures.");
        receipt.Outcome("fundraisers that were never published").Should().Be((ErasureOutcome.Deleted, 1));

        // Somebody who gave still reads what it was for and how it went. Nobody else can give to it.
        var open = await DataAsync(await supporter.Client.GetAsync($"{Fundraisers}/{published}"));
        open.GetProperty("status").GetString().Should().Be("Closed");
        open.GetProperty("story").GetString().Should().Be("The whole story, at length.");
        open.GetProperty("organizerName").GetString().Should().Be(Nobody);
        (open.TryGetProperty("coverImage", out var cover) && cover.ValueKind != JsonValueKind.Null).Should().BeFalse();
        open.GetProperty("gallery").GetArrayLength().Should().Be(0);
        open.GetProperty("canDonate").GetBoolean().Should().BeFalse();
        open.GetProperty("progress").GetProperty("raised").GetProperty("amount").GetDecimal().Should().Be(10m);
        var update = (await DataAsync(await supporter.Client.GetAsync($"{Fundraisers}/{published}/updates")))
            .GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        update.GetProperty("authorName").GetString().Should().Be(Nobody);
        update.GetProperty("body").GetString().Should().Be("Two more weeks, then the tiles.");
        update.GetProperty("mediaReferences").GetArrayLength().Should().Be(0);
        (await RowAsync<Donation>(row => row.Id == DonationId.From(gift))).Message.Should().Be("For the roof.");
        (await supporter.Client.PostAsJsonAsync($"{Root}/donations", Gift(cause, 5m), JsonOptions)).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "the money stops with the fundraiser");

        var collector = await RowAsync<DonationCause>(row => row.Code == cause);
        collector.OrganizerName.Should().Be(Nobody);
        collector.ContactPhone.Should().BeNull();
        collector.ContactWhatsapp.Should().BeNull();
        collector.MediaReference.Should().BeNull();
        collector.RaisedMinorUnits.Should().Be(1_000);

        // What nobody ever saw is gone; what an organisation runs is the organisation's.
        (await RowsAsync<Campaign>(row => row.Id == CampaignId.From(draft))).Should().BeEmpty();
        var theirs = await RowAsync<Campaign>(row => row.Id == CampaignId.From(forAGroup));
        theirs.Status.Should().Be(CampaignStatus.Published);
        theirs.OrganizerName.Should().Be("Harbour Street Association");
        theirs.CoverImageReference.Should().Be("media:cover");
        theirs.GalleryReferences.Should().Equal("media:storm", "media:yard");
        var collectors = await RowAsync<DonationCause>(row => row.Id == theirs.CauseId!);
        collectors.IsActive.Should().BeTrue();
        collectors.MediaReference.Should().Be("media:cover");
        (await RowAsync<CampaignUpdate>(row => row.CampaignId == theirs.Id)).Should().Match<CampaignUpdate>(row =>
            row.AuthorName == "Harbour Street Association" && row.MediaReferences == "media:beams");
    }

    // ── What was never money ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_payout_address_goes_unless_a_payout_is_on_its_way_to_it()
    {
        var member = await PersonAsync();
        await DestinationAsync(member, "Stripe ••••1234", "stripe");
        var paid = await DestinationAsync(member, "Barclays ••••4417", "test-settlement");
        var awaited = await DestinationAsync(member, "Monzo ••••9920", "test-settlement");
        await WithdrawalAsync(member, "Barclays ••••4417", paid, finished: true);
        await WithdrawalAsync(member, "Monzo ••••9920", awaited, finished: false);

        var receipt = await EraseAsync(member);

        receipt.Outcome("payout destinations").Should().Be((ErasureOutcome.Deleted, 2));
        receipt.Outcome("payout destinations money is on its way to").Should().Be((ErasureOutcome.Retained, 1));
        receipt.Result("payout destinations money is on its way to").Reason.Should().Be(
            "A payout is still on its way to it. "
            + "Your payout account with Stripe is yours, and we do not close it. Sign in to Stripe to close it.");
        (await RowsAsync<PayoutDestination>(row => row.OwnerUserId == member.Id)).Should().ContainSingle()
            .Which.Id.Should().Be(awaited);

        // Once it has arrived, a second run takes the address too.
        await InScopeAsync(async services =>
        {
            var arriving = await services.GetRequiredService<DiasporaDbContext>().Set<Withdrawal>()
                .SingleAsync(row => row.DestinationId == awaited);
            arriving.MarkProcessing("test-settlement", "PAYOUT-2", DateTimeOffset.UtcNow);
            arriving.MarkCompleted(DateTimeOffset.UtcNow);
        });
        (await Factory.EraseModuleAsync(Module, member.Id)).Outcome("payout destinations")
            .Should().Be((ErasureOutcome.Deleted, 1));
        (await RowsAsync<PayoutDestination>(row => row.OwnerUserId == member.Id)).Should().BeEmpty();
    }

    // ── The other side of the desk ───────────────────────────────────────────────────────────

    /// <summary>
    /// A decision somebody made as staff is part of the record it was made on. It keeps their identifier, which points
    /// at an account that names nobody.
    /// </summary>
    [Fact]
    public async Task What_they_decided_as_staff_stays_with_the_member_it_was_about()
    {
        var staff = await PersonAsync();
        var member = await PersonAsync();
        await CreditAsync(member, 600, grantedBy: staff.Id);
        await PointsAsync(member, staff.Id);
        await InScopeAsync(services =>
        {
            services.GetRequiredService<DiasporaDbContext>().Add(FinancialPolicy.Publish(
                FinancialPolicyId.From(Guid.NewGuid()), $"test.policy.{Guid.NewGuid():N}",
                FinancialPolicyKind.ProductPricing, PolicyScopeKind.Platform, null, 1,
                DateWindow.Create(DateTimeOffset.UtcNow, null), "A price for the winter.", DateTimeOffset.UtcNow,
                publishedByUserId: staff.Id));

            return Task.CompletedTask;
        });
        var members = await DownloadAsync(member.Id);

        var receipt = await EraseAsync(staff);

        receipt.Outcome("decisions you made about other members' money").Should().Be((ErasureOutcome.Retained, 4),
            "a grant of credit, a grant of points, a hold on them, and a policy");
        receipt.Result("decisions you made about other members' money").Reason.Should().Be(
            "Decisions made as staff belong to the record of what they are about, and stay with it.");
        (await RowAsync<CreditGrant>(row => row.OwnerId == member.Id)).GrantedByUserId.Should().Be(staff.Id);
        (await RowAsync<FinancialPolicy>(row => row.PublishedByUserId == staff.Id)).Description
            .Should().Be("A price for the winter.");
        (await DownloadAsync(member.Id)).Should().Be(members);
    }

    // ── The download ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_download_gives_back_every_record_and_nobody_elses()
    {
        var member = await PersonAsync();
        var supporter = await EverythingAsync(member);

        var sections = await Factory.ExportModuleAsync(Module, member.Id);

        sections.Where(section => section.WithheldReason is null)
            .Select(section => (section.DataSet, section.Records.Count)).Should().Equal(
                ("financial account", 1),
                ("wallets", 4),
                ("wallet statement", 1),
                ("platform credit", 1),
                ("requests to give you credit", 1),
                ("payments", 2),
                ("payments from other members", 1),
                ("invoices", 1),
                ("refund requests", 1),
                ("subscriptions", 1),
                ("purchases", 1),
                ("promoted placements", 1),
                ("promotion codes you used", 1),
                ("membership fees you paid", 1),
                ("ad campaigns", 2),
                ("donations", 2),
                ("recurring donations", 1),
                ("community contributions", 1),
                ("pledges of goods, time or skills", 1),
                ("withdrawals", 2),
                ("payout destinations", 2),
                ("points you turned into money", 1),
                ("requests to give you points", 1),
                ("reward points", 1),
                ("reward points history", 1),
                ("fundraisers", 3),
                ("updates on your fundraisers", 2));

        // Their own words and figures, as they would read them.
        sections.Records("financial account").Single()["name"].Should().Be("Amara Okafor");
        sections.Records("donations").Select(row => row["message"]).Should().BeEquivalentTo(
            ["For the well.", "From a neighbour."]);
        sections.Records("withdrawals").Select(row => row["to"]).Should().Contain($"Paypal {Email}");
        sections.Records("fundraisers").Should().OnlyContain(row =>
            Equals(row["raisedForName"], "The village school")
            && ((IEnumerable<string>)row["pictures"]!).SequenceEqual(
                new[] { "media:cover", "media:storm", "media:yard" }));
        var line = sections.Records("wallet statement").Single();
        line["amount"].Should().Be(12.50m);
        line["balanceAfter"].Should().Be(12.50m);
        line["currency"].Should().Be("GBP");
        line["reason"].Should().Be("Sorry about the outage on 3 November.", "and not who agreed to it");
        sections.Records("payout destinations")[0].Keys.Should().BeEquivalentTo(
            "label", "kind", "provider", "currency", "country", "isVerified", "addedAt", "verifiedAt", "removedAt");

        // Never the key a payout is sent with, never who on the staff did anything, never who gave to them.
        var values = sections.AllValues();
        values.Should().NotContain(value => value.Contains(Token, StringComparison.OrdinalIgnoreCase));
        foreach (var somebodyElse in new[] { Granter, Approver, supporter })
        {
            values.Should().NotContain(
                value => value.Contains(somebodyElse.ToString(), StringComparison.OrdinalIgnoreCase));
        }

        sections.AllKeys().Should().NotContain(key =>
            key.Contains("token", StringComparison.OrdinalIgnoreCase)
            || key.Contains("userId", StringComparison.OrdinalIgnoreCase)
            || key.Contains("createdBy", StringComparison.OrdinalIgnoreCase)
            || key.Contains("risk", StringComparison.OrdinalIgnoreCase));
        values.Should().NotContain("Eleven accounts from one phone.");
        values.Should().NotContain("Ask before you approve this one.");

        // What is held back is named for everybody alike, or its being there would say what it holds back.
        foreach (var id in new[] { member.Id, Guid.NewGuid() })
        {
            (await Factory.ExportModuleAsync(Module, id)).Where(section => section.WithheldReason is not null)
                .Select(section => (section.DataSet, section.Records.Count, section.WithheldReason)).Should().Equal(
                    ("reward holds", 0,
                        "Whether points were ever held for review, and why, is the safety team's private record."),
                    ("staff notes on credit and points", 0,
                        "What staff write to each other when they give or refuse credit or points is their private "
                        + "record."));
        }

        (await Factory.ExportAccountAsync(member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    // ── Running it ───────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The module's erasure as the platform runs it once the thirty days are over: it does what it said it would, and
    /// asked again it finds only what it kept.
    /// </summary>
    private async Task<IReadOnlyList<ErasureResult>> EraseAsync(Person member)
    {
        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        var receipt = await Factory.EraseModuleAsync(Module, member.Id);

        preview.ShouldMatchErasure(receipt);
        ShouldHoldOnlyWhatWasKept(await Factory.EraseModuleAsync(Module, member.Id), receipt);

        return receipt;
    }

    /// <summary>
    /// A later run reports what is kept as it did before, and nothing else. The statement alone is longer, by the line
    /// that took back the credit.
    /// </summary>
    private static void ShouldHoldOnlyWhatWasKept(
        IReadOnlyList<ErasureResult> again, IReadOnlyList<ErasureResult> first)
    {
        var credit = first.Outcome("unspent platform credit").Count;

        again.Select(result => (result.DataSet, result.Outcome, result.RecordsAffected)).Should().Equal(
            first.Select(result => result.Outcome == ErasureOutcome.Retained
                ? (result.DataSet, result.Outcome,
                    result.RecordsAffected + (result.DataSet == "wallet statement" ? credit : 0))
                : (result.DataSet, ErasureOutcome.NothingHeld, 0)));
    }

    private async Task<string> DownloadAsync(Guid member) =>
        JsonSerializer.Serialize(await Factory.ExportModuleAsync(Module, member), JsonOptions);

    private async Task<string> BooksReasonAsync()
    {
        using var scope = Factory.Services.CreateScope();

        return await Task.FromResult(
            scope.ServiceProvider.GetRequiredService<IErasureRetention>().FinancialRecordsReason);
    }

    private T Sweep<T>()
        where T : IHostedService =>
        Factory.Services.GetServices<IHostedService>().OfType<T>().Single();

    private static IIntegrationEvent[] LateFacts(Guid member) =>
    [
        new UserRegisteredIntegrationEvent
        {
            UserId = member,
            FullName = "Amara Okafor",
            Nationality = "NG",
            CountryOfResidence = "GB",
            PreferredLanguage = "en"
        },
        new VerificationApprovedIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = member,
            VerificationType = "Identity",
            Partial = false,
            ApprovedAt = DateTimeOffset.UtcNow
        },
        new RewardPointsGrantedIntegrationEvent
        {
            MemberUserId = member,
            Points = 40,
            Source = "referral",
            GrantReference = $"late:{Guid.NewGuid():N}",
            GrantedAt = DateTimeOffset.UtcNow
        },
        new VerificationRevokedIntegrationEvent
        {
            VerificationId = Guid.NewGuid(),
            UserId = member,
            VerificationType = "Identity",
            Reason = "The document was not theirs.",
            EndedMemberVerification = true,
            RevokedAt = DateTimeOffset.UtcNow
        }
    ];

    private async Task ShouldHoldAClosedAccountAndNothingElseAsync(Person member)
    {
        var account = await AccountAsync(member);
        account.Status.Should().Be(FinancialAccountStatus.Closed);
        account.DisplayName.Should().Be(Nobody);
        (await WalletsAsync(member)).Should().HaveCount(4).And.OnlyContain(row => row.Status == WalletStatus.Closed);
        (await RowsAsync<RewardAccount>(row => row.MemberUserId == member.Id)).Should().BeEmpty();
    }

    // ── People and what they hold ────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    /// <summary>
    /// A member whose account takes money in and lets it out. It was opened by their registration, in the currency of
    /// where they live, so they hold two wallets in that and two in pounds.
    /// </summary>
    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        await Factory.DrainOutboxAsync();
        await InScopeAsync(async services =>
        {
            var identities = services.GetRequiredService<FinancialIdentityService>();

            await identities.ActivateAsync(
                await identities.GetOrCreateAsync(auth.User.Id, FinancialAccountType.Personal, "GBP"));
        });

        return new Person(auth.User.Id, client);
    }

    /// <summary>
    /// One of everything this module can hold about a member, so that a receipt and a download have each of it.
    /// Answers with somebody who gave to their fundraiser.
    /// </summary>
    private async Task<Guid> EverythingAsync(Person member)
    {
        var now = DateTimeOffset.UtcNow;
        var supporter = Guid.NewGuid();
        var account = await AccountAsync(member);
        var wallet = await WalletAsync(member, WalletType.Primary);
        await CreditAsync(member, 1_250);
        await CreditRequestAsync(member);
        await PointsAsync(member, Granter);
        await AdAsync(member, paid: true);
        await AdAsync(member, paid: false);
        await SubscriptionAsync(member, now);
        await OrganisationFundraiserAsync(member);
        var paid = await DestinationAsync(member, "Stripe ••••1234", "stripe");
        var awaited = await DestinationAsync(member, "Barclays ••••4417", "test-settlement");
        await WithdrawalAsync(member, $"Paypal {Email}", paid, finished: true);
        await WithdrawalAsync(member, "Barclays ••••4417", awaited, finished: false);

        await InScopeAsync(services =>
        {
            var db = services.GetRequiredService<DiasporaDbContext>();
            var number = Interlocked.Increment(ref _numbers);
            var subject = SubjectReference.Create(MonetizationSubjectType.Event, Guid.NewGuid());

            // A purchase by card, with its invoice, a promotion, and money they asked back.
            var payment = Captured(member, account, 1_500, "A place at the top of the list");
            var purchase = MonetizationPurchase.Record(
                MonetizationPurchaseId.From(Guid.NewGuid()), member.Id, account.Id,
                MonetizationProductId.From(Guid.NewGuid()), "event.featured", MonetizationProductCategory.FeaturedEvent,
                subject, Pounds(2_000), Pounds(1_500), now);
            var asked = RefundRequest.Raise(
                RefundRequestId.From(Guid.NewGuid()), payment.Id, member.Id, Pounds(1_500), RefundReason.NotDelivered,
                "It never appeared.", now);
            asked.Reject(Granter, "It ran for its full seven days.", now);
            db.AddRange(
                payment,
                Received(supporter, account, 900, "A used lamp"),
                purchase,
                asked,
                Invoice.Issue(
                    InvoiceId.From(Guid.NewGuid()), 2020, 70_000 + number, member.Id, payment.Id,
                    InvoiceSourceKind.Purchase, purchase.Id.Value, "Featured event", Pounds(2_000), Pounds(500),
                    subject, "WINTER25", now, now.AddDays(7), now, now),
                PromotionRedemption.Record(
                    PromotionRedemptionId.From(Guid.NewGuid()), PromotionId.From(Guid.NewGuid()), "WINTER25", member.Id,
                    Pounds(500), now, purchase.Id, "event.featured"),
                MembershipPaymentBinding.Record(
                    MembershipPaymentBindingId.From(Guid.NewGuid()), Guid.NewGuid(),
                    PaymentIntentId.From(Guid.NewGuid()), member.Id, Pounds(1_200), now, now, Guid.NewGuid()),
                Placed(member, now));

            // What they gave: in their name, without it, every month, to a fund, and in blankets.
            var cause = DonationCause.Open(
                DonationCauseId.From(Guid.NewGuid()), $"well-{Guid.NewGuid():N}", "A well for the village",
                "Forty metres down.", BeneficiaryType.Community, "The well committee", "GBP", now);
            var hidden = Captured(member, account, 800, "Donation");
            var anonymous = Given(null, cause, 800, "From a neighbour.");
            anonymous.AttachPayment(hidden.Id);
            db.AddRange(
                cause,
                hidden,
                anonymous,
                Given(member.Id, cause, 600, "For the well."),
                RecurringDonation.Schedule(
                    RecurringDonationId.From(Guid.NewGuid()), member.Id, cause, Pounds(400), 1, now).Value,
                CommunityContribution.Monetary(
                    CommunityContributionId.From(Guid.NewGuid()), ContributionFundId.From(Guid.NewGuid()), "winter",
                    member.Id, false, Pounds(900), Receipt("CON"), now, "Stay warm."),
                CommunityContribution.Pledged(
                    CommunityContributionId.From(Guid.NewGuid()), ContributionFundId.From(Guid.NewGuid()), "winter",
                    member.Id, false, ContributionKind.Goods, PledgeDetail.Create(12, "blankets", "Wool, hardly used"),
                    Receipt("CON"), now, "I can drive them over."),
                RewardConversion.Record(
                    RewardConversionId.From(Guid.NewGuid()), member.Id, 200, Pounds(200), 1m, wallet.Id, now));

            // What they raised: one people gave to, with an update, and one nobody has seen.
            var raised = Raised(member.Id, "Amara Okafor", "A roof before the rains");
            var collector = Published(raised, now);
            db.AddRange(
                raised,
                collector,
                Given(supporter, collector, 1_000, "For the roof."),
                CampaignUpdate.Publish(
                    CampaignUpdateId.From(Guid.NewGuid()), raised, member.Id, "The beams are up", "Two more weeks.",
                    now, ["media:beams"]).Value,
                Raised(member.Id, "Amara Okafor", "Something for the school"));

            return Task.CompletedTask;
        });

        return supporter;
    }

    /// <summary>A monthly gift, a plan whose month is over, a placement that renews itself, and a running ad.</summary>
    private async Task RunningAsync(Person member, string cause)
    {
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/donations", Gift(cause, 10m, everyMonths: 1), JsonOptions));
        await SubscriptionAsync(member, DateTimeOffset.UtcNow.AddDays(-40));
        await AdAsync(member, paid: true);
        await InScopeAsync(services =>
        {
            services.GetRequiredService<DiasporaDbContext>().Add(Placed(member, DateTimeOffset.UtcNow));

            return Task.CompletedTask;
        });
    }

    private Task SubscriptionAsync(Person member, DateTimeOffset since) =>
        InScopeAsync(async services =>
        {
            var plan = SubscriptionPlan.Define(
                SubscriptionPlanId.From(Guid.NewGuid()), $"plus-{Guid.NewGuid():N}", "Plus", "More of everything.",
                SubscriptionTier.Premium, BillingInterval.Monthly, Pounds(700), since);
            var db = services.GetRequiredService<DiasporaDbContext>();
            var account = await db.Set<FinancialAccount>().SingleAsync(row => row.OwnerId == member.Id);

            db.AddRange(plan, Subscription.Start(
                SubscriptionId.From(Guid.NewGuid()), member.Id, account.Id, plan, since, Guid.NewGuid));
        });

    private static Placement Placed(Person member, DateTimeOffset now)
    {
        var placement = Placement.Purchase(
            PlacementId.From(Guid.NewGuid()), SubjectReference.Create(MonetizationSubjectType.Event, Guid.NewGuid()),
            PlacementKind.Featured, DateWindow.Create(now, now.AddDays(60)), 1m, member.Id, "event.featured", now);
        placement.Activate(now);
        placement.SetAutoRenew(true, now);

        return placement;
    }

    private Task AdAsync(Person member, bool paid, bool refused = false) =>
        InScopeAsync(services =>
        {
            var now = DateTimeOffset.UtcNow;
            var ad = AdCampaign.Draft(
                AdCampaignId.From(Guid.NewGuid()), member.Id, "Ama's winter sale", AdCampaignObjective.Traffic,
                Pounds(5_000), DateWindow.Create(now.AddMinutes(-5), now.AddDays(60))).Value;
            ad.SetCreative(Guid.NewGuid(), "Coats from Ama", "Come and see me at the Tuesday market.", "Call Ama");

            if (paid)
            {
                ad.Submit(now).IsSuccess.Should().BeTrue();
                ad.MarkFunded(MonetizationPurchaseId.From(Guid.NewGuid())).IsSuccess.Should().BeTrue();
            }

            if (paid && refused)
            {
                ad.Reject(Granter, "A phone number may not be in the text.", now).IsSuccess.Should().BeTrue();
                ad.Appeal("It is my own number.", now).IsSuccess.Should().BeTrue();
            }
            else if (paid)
            {
                ad.Approve(Granter, "Fine.", now).IsSuccess.Should().BeTrue();
                ad.Activate(now).IsSuccess.Should().BeTrue();
            }

            services.GetRequiredService<DiasporaDbContext>().Add(ad);

            return Task.CompletedTask;
        });

    private Task CreditRequestAsync(Person member) =>
        InScopeAsync(services =>
        {
            services.GetRequiredService<DiasporaDbContext>().Add(CreditGrantRequest.Raise(
                CreditGrantRequestId.From(Guid.NewGuid()), member.Id, Pounds(9_000), CreditKind.Compensation,
                "Ask before you approve this one.", null, Granter, DateTimeOffset.UtcNow));

            return Task.CompletedTask;
        });

    /// <summary>Points somebody on the staff gave and somebody held, and a request for more of them.</summary>
    private Task PointsAsync(Person member, Guid staff) =>
        InScopeAsync(services =>
        {
            var now = DateTimeOffset.UtcNow;
            var points = RewardAccount.Open(RewardAccountId.From(Guid.NewGuid()), member.Id, now);
            points.Grant(Guid.NewGuid(), 300, "goodwill", $"grant:{Guid.NewGuid():N}", now, staff, "A thank-you.");
            points.BlockConversion(Guid.NewGuid(), "Eleven accounts from one phone.", staff, now);
            services.GetRequiredService<DiasporaDbContext>().AddRange(
                points,
                RewardGrantRequest.Raise(
                    RewardGrantRequestId.From(Guid.NewGuid()), member.Id, 5_000, "goodwill", $"ask:{Guid.NewGuid():N}",
                    "Ask before you approve this one.", Granter, now));

            return Task.CompletedTask;
        });

    private async Task CreditAsync(Person member, long minorUnits, Guid? grantedBy = null) =>
        await InScopeAsync(async services =>
        {
            var issued = await services.GetRequiredService<CreditGrantIssuer>().IssueAsync(
                member.Id, Pounds(minorUnits), CreditKind.Compensation, "Sorry about the outage on 3 November.",
                expiresAt: null, grantedBy ?? Granter, Approver, DateTimeOffset.UtcNow);

            issued.IsSuccess.Should().BeTrue(issued.IsFailure ? issued.Error.Description : null);
        });

    private async Task<PayoutDestinationId> DestinationAsync(Person member, string label, string provider)
    {
        var id = PayoutDestinationId.From(Guid.NewGuid());
        var account = await AccountAsync(member);

        await InScopeAsync(services =>
        {
            var destination = PayoutDestination.Register(
                id, member.Id, account.Id, PayoutDestinationKind.BankAccount, label, "GBP", DateTimeOffset.UtcNow,
                provider, Token, "GB");
            destination.Verify(DateTimeOffset.UtcNow);
            services.GetRequiredService<DiasporaDbContext>().Add(destination);

            return Task.CompletedTask;
        });

        return id;
    }

    private async Task WithdrawalAsync(
        Person member, string label, PayoutDestinationId? destination = null, bool finished = true)
    {
        var account = await AccountAsync(member);
        var wallet = await WalletAsync(member, WalletType.Primary);

        await InScopeAsync(services =>
        {
            var now = DateTimeOffset.UtcNow;
            var withdrawal = Withdrawal.Request(
                WithdrawalId.From(Guid.NewGuid()), member.Id, account.Id, wallet.Id,
                destination ?? PayoutDestinationId.From(Guid.NewGuid()), label, Pounds(2_000), Pounds(100), now);

            if (finished)
            {
                withdrawal.MarkProcessing("paypal", "PAYOUT-1", now);
                withdrawal.MarkCompleted(now);
            }

            services.GetRequiredService<DiasporaDbContext>().Add(withdrawal);

            return Task.CompletedTask;
        });
    }

    /// <summary>A fundraiser an organisation runs. This member posted it, and the name on it is not theirs.</summary>
    private async Task<Guid> OrganisationFundraiserAsync(Person member)
    {
        var now = DateTimeOffset.UtcNow;
        var fundraiser = Raised(member.Id, "Harbour Street Association", "A minibus for the elders", Guid.NewGuid());
        var cause = Published(fundraiser, now);
        var update = CampaignUpdate.Publish(
            CampaignUpdateId.From(Guid.NewGuid()), fundraiser, member.Id, "It is ordered", "It comes in March.", now,
            ["media:beams"]).Value;

        await InScopeAsync(services =>
        {
            services.GetRequiredService<DiasporaDbContext>().AddRange(fundraiser, cause, update);

            return Task.CompletedTask;
        });

        return fundraiser.Id.Value;
    }

    private async Task<string> FundAsync()
    {
        var code = $"winter-{Guid.NewGuid():N}"[..24];

        await InScopeAsync(services =>
        {
            services.GetRequiredService<DiasporaDbContext>().Add(ContributionFund.Establish(
                ContributionFundId.From(Guid.NewGuid()), code, "Winter fund", "Coats and blankets.", "GBP",
                DateTimeOffset.UtcNow));

            return Task.CompletedTask;
        });

        return code;
    }

    // ── What they do over HTTP ───────────────────────────────────────────────────────────────

    private static async Task<(Guid Id, string Cause)> FundraiserAsync(Person organiser, bool publish = true)
    {
        var id = (await DataAsync(await organiser.Client.PostAsJsonAsync(
                Fundraisers,
                new
                {
                    title = "A roof before the rains",
                    summary = "The storm took it.",
                    story = "The whole story, at length.",
                    category = "Emergency",
                    targetAmount = 100m,
                    currency = "GBP",
                    deadline = DateTimeOffset.UtcNow.AddDays(90),
                    beneficiaryType = "Member",
                    beneficiaryName = "Kofi Boateng",
                    countryCode = "GB",
                    coverImage = "media:cover",
                    gallery = new[] { "media:storm", "media:yard" },
                    acceptedTerms = true
                },
                JsonOptions)))
            .GetProperty("campaignId").GetGuid();

        if (!publish)
        {
            return (id, string.Empty);
        }

        await DataAsync(await organiser.Client.PostAsJsonAsync($"{Fundraisers}/{id}/submit", new { }));
        var published = await DataAsync(await organiser.Client.PostAsJsonAsync($"{Fundraisers}/{id}/publish", new { }));

        return (id, published.GetProperty("causeCode").GetString()!);
    }

    private static object Gift(
        string cause, decimal amount, string? message = null, bool isAnonymous = false, int? everyMonths = null) =>
        new
        {
            amount,
            currency = "GBP",
            causeCode = cause,
            isAnonymous,
            message,
            methodKind = "Card",
            idempotencyKey = Guid.NewGuid().ToString("N"),
            recurringIntervalMonths = everyMonths
        };

    /// <summary>A gift that arrived: promised, authorised and taken, over the member's own routes.</summary>
    private static async Task<Guid> GiveAsync(
        Person donor, string cause, decimal amount, string message, bool isAnonymous = false)
    {
        var gift = await DataAsync(await donor.Client.PostAsJsonAsync(
            $"{Root}/donations", Gift(cause, amount, message, isAnonymous), JsonOptions));
        await TakeAsync(donor, gift.GetProperty("payment").GetProperty("paymentIntentId").GetGuid());

        return gift.GetProperty("donationId").GetGuid();
    }

    private static async Task PledgeAsync(Person donor, string fund, string what, bool isAnonymous) =>
        await DataAsync(await donor.Client.PostAsJsonAsync(
            $"{Root}/contributions",
            new
            {
                fundCode = fund,
                kind = "Goods",
                pledgeQuantity = 3m,
                pledgeUnit = "boxes",
                pledgeDescription = what,
                isAnonymous
            },
            JsonOptions));

    private static async Task<Guid> BuyAsync(Person buyer, decimal amount, string method)
    {
        var id = (await DataAsync(await buyer.Client.PostAsJsonAsync(
                $"{Root}/payment-intents",
                new { amount, currency = "GBP", methodKind = method, description = "A boost for a listing" },
                JsonOptions)))
            .GetProperty("paymentIntentId").GetGuid();
        await TakeAsync(buyer, id, isInOneStep: method == "Wallet");

        return id;
    }

    /// <summary>A card is asked first and taken from afterwards. A wallet is taken from at once.</summary>
    private static async Task TakeAsync(Person payer, Guid payment, bool isInOneStep = false)
    {
        await DataAsync(await payer.Client.PostAsJsonAsync($"{Root}/payment-intents/{payment}/authorize", new { }));

        if (!isInOneStep)
        {
            await DataAsync(await payer.Client.PostAsJsonAsync($"{Root}/payment-intents/{payment}/capture", new { }));
        }
    }

    private Task<HttpResponseMessage> RefundAsync(Guid payment) =>
        HttpClient.PostAsJsonAsync(
            new Uri($"{Root}/payment-intents/{payment}/refunds", UriKind.Relative),
            new { reason = "Goodwill", note = "They asked for it before they left." });

    // ── The books ────────────────────────────────────────────────────────────────────────────

    /// <summary>Moves money between the platform and a member's own wallet; a negative figure takes it back.</summary>
    private Task PayInAsync(Person member, long minorUnits, string description = "A refund that landed late") =>
        MoveAsync(member, WalletType.Primary, minorUnits, description);

    private Task SpendCreditAsync(Person member, long minorUnits) =>
        MoveAsync(member, WalletType.Promotional, -minorUnits, "A boost paid with credit");

    private Task MoveAsync(Person member, WalletType walletType, long minorUnits, string description) =>
        InScopeAsync(async services =>
        {
            var identities = services.GetRequiredService<FinancialIdentityService>();
            var clearing = (await identities.PlatformWalletAsync(WalletType.Clearing, "GBP"))!;
            var theirs = await services.GetRequiredService<DiasporaDbContext>().Set<Wallet>().SingleAsync(row =>
                row.OwnerId == member.Id && row.WalletType == walletType && row.Currency == "GBP");
            var (from, to) = minorUnits > 0 ? (clearing, theirs) : (theirs, clearing);

            LedgerPostingLeg Leg(Wallet wallet, LedgerDirection direction) => new()
            {
                WalletId = wallet.Id,
                Direction = direction,
                Amount = Pounds(Math.Abs(minorUnits)),
                EntryType = LedgerEntryType.Adjustment
            };

            var posted = await services.GetRequiredService<ILedgerPostingService>().PostAsync(new LedgerPostingRequest
            {
                TransactionType = TransactionType.Adjustment,
                Amount = Pounds(Math.Abs(minorUnits)),
                Description = description,
                Audit = AuditStamp.Create(
                    FinancialActor.System("IntegrationSuite"), FinancialSource.System, "Set up by a test."),
                Legs = [Leg(from, LedgerDirection.Debit), Leg(to, LedgerDirection.Credit)],
                Reference = $"integration-suite:{Guid.NewGuid():N}"
            });

            posted.IsSuccess.Should().BeTrue(posted.IsFailure ? posted.Error.Description : null);
        });

    /// <summary>Every line and every transaction there is, whole, by its identifier.</summary>
    private sealed record Books(
        Dictionary<Guid, string> Lines, Dictionary<Guid, string> Transactions, Dictionary<Guid, long> Left)
    {
        public void ShouldBalance() =>
            Left.Values.Should().OnlyContain(left => left == 0, "what one side pays, the other receives");
    }

    private Task<Books> BooksAsync() =>
        Factory.ReadAsync(async db =>
        {
            var lines = await db.Set<LedgerEntry>().IgnoreQueryFilters().AsNoTracking().ToListAsync();
            var transactions = await db.Set<FinancialTransaction>().IgnoreQueryFilters().AsNoTracking().ToListAsync();

            return new Books(
                lines.ToDictionary(
                    row => row.Id.Value,
                    row => Whole(
                        row.WalletId.Value, row.TransactionId.Value, row.Sequence, row.EntryType, row.Direction,
                        row.Bucket, row.AmountMinorUnits, row.Currency, row.BalanceBeforeMinorUnits,
                        row.BalanceAfterMinorUnits,
                        row.Audit.Actor.UserId, row.Audit.Reason, row.OccurredAt)),
                transactions.ToDictionary(
                    row => row.Id.Value,
                    row => Whole(
                        row.TransactionType, row.Status, row.AmountMinorUnits, row.Currency, row.EntryCount,
                        row.Description, row.Audit.Reason, row.InitiatedByUserId, row.Reference, row.OccurredAt)),
                lines.GroupBy(row => row.TransactionId.Value).ToDictionary(
                    group => group.Key,
                    group => group.Sum(row =>
                        row.Direction == LedgerDirection.Credit ? row.AmountMinorUnits : -row.AmountMinorUnits)));
        });

    private static string Whole(params object?[] fields) =>
        "|" + string.Join('|', fields.Select(field => Convert.ToString(field, CultureInfo.InvariantCulture))) + "|";

    private Task<List<string>> StatementAsync(Person member) =>
        Factory.ReadAsync(async db =>
        {
            var wallets = await db.Set<Wallet>()
                .Where(row => row.OwnerId == member.Id)
                .Select(row => row.Id)
                .ToListAsync();

            return await db.Set<LedgerEntry>().Where(row => wallets.Contains(row.WalletId))
                .Join(
                    db.Set<FinancialTransaction>(),
                    entry => entry.TransactionId,
                    transaction => transaction.Id,
                    (entry, transaction) => transaction.Description + " " + entry.Audit.Reason)
                .ToListAsync();
        });

    /// <summary>What a wallet says it holds is what its lines say it holds, added up from nothing.</summary>
    private async Task FiguresShouldFollowTheLinesAsync(WalletId id)
    {
        var (stored, rebuilt) = await Factory.ReadAsync(async db =>
        {
            var wallet = await db.Set<Wallet>().AsNoTracking().SingleAsync(row => row.Id == id);
            var again = await db.Set<Wallet>().AsNoTracking().SingleAsync(row => row.Id == id);
            again.RebuildFrom(await db.Set<LedgerEntry>().AsNoTracking()
                .Where(row => row.WalletId == id)
                .OrderBy(row => row.Sequence)
                .ToListAsync());

            return (Figures(wallet), Figures(again));
        });

        rebuilt.Should().Be(stored);

        static (long, long, long, long, long, long) Figures(Wallet wallet) =>
            (wallet.AvailableMinorUnits, wallet.PendingMinorUnits, wallet.ReservedMinorUnits,
                wallet.LifetimeCreditMinorUnits, wallet.LifetimeDebitMinorUnits, wallet.EntryCount);
    }

    /// <summary>How many payments, gifts and lines on a statement there are about somebody.</summary>
    private Task<(int Payments, int Gifts, int Lines)> MoneyAsync(Guid member) =>
        Factory.ReadAsync(async db =>
        {
            var wallets = await db.Set<Wallet>()
                .Where(row => row.OwnerId == member)
                .Select(row => row.Id)
                .ToListAsync();

            return (
                await db.Set<PaymentIntent>().CountAsync(row => row.PayerUserId == member),
                await db.Set<Donation>().CountAsync(row => row.DonorUserId == member),
                await db.Set<LedgerEntry>().CountAsync(row => wallets.Contains(row.WalletId)));
        });

    // ── Rows ─────────────────────────────────────────────────────────────────────────────────

    private static Money Pounds(long minorUnits) => Money.FromMinorUnits(minorUnits, "GBP");

    private static string Receipt(string kind) => $"{kind}-{Guid.NewGuid():N}"[..28];

    private static PaymentIntent Captured(Person payer, FinancialAccount account, long minorUnits, string description)
    {
        var now = DateTimeOffset.UtcNow;
        var payment = PaymentIntent.Create(
            PaymentIntentId.From(Guid.NewGuid()), payer.Id, account.Id, Pounds(minorUnits), PaymentMethodKind.Card,
            description, now);
        payment.Submit(Guid.NewGuid(), now, "simulated");
        payment.Authorize(Guid.NewGuid(), GatewayReference.Create("simulated", $"ref-{Guid.NewGuid():N}"), now);
        payment.Capture(Pounds(minorUnits), now);

        return payment;
    }

    /// <summary>What another member paid this one, from wallet to wallet.</summary>
    private static PaymentIntent Received(Guid payer, FinancialAccount to, long minorUnits, string description)
    {
        var now = DateTimeOffset.UtcNow;
        var payment = PaymentIntent.Create(
            PaymentIntentId.From(Guid.NewGuid()), payer, FinancialAccountId.From(Guid.NewGuid()), Pounds(minorUnits),
            PaymentMethodKind.Wallet, description, now,
            SubjectReference.Create(MonetizationSubjectType.MarketplaceListing, Guid.NewGuid()),
            purpose: PaymentPurpose.DirectPayment,
            payee: new PaymentPayee(to.Id, to.OwnerId, to.AccountType));
        payment.Submit(Guid.NewGuid(), now, "wallet");
        payment.Authorize(Guid.NewGuid(), GatewayReference.Create("wallet", $"ref-{Guid.NewGuid():N}"), now);
        payment.Capture(Pounds(minorUnits), now);

        return payment;
    }

    private static Donation Given(Guid? donor, DonationCause cause, long minorUnits, string message) =>
        Donation.Pledge(
            DonationId.From(Guid.NewGuid()), donor, donor is null, cause.BeneficiaryType, Pounds(minorUnits),
            Receipt("DON"), DateTimeOffset.UtcNow, causeId: cause.Id, causeCode: cause.Code, message: message);

    private static Campaign Raised(Guid organiser, string name, string title, Guid? organisation = null) =>
        Campaign.Open(
            CampaignId.From(Guid.NewGuid()), organiser, name, title, "The short of it.", "The whole story, at length.",
            CampaignCategory.CommunityProject, BeneficiaryType.Community, "The village school", "GBP", 2,
            acceptedTerms: true, DateTimeOffset.UtcNow, organizationId: organisation,
            coverImageReference: "media:cover", gallery: ["media:storm", "media:yard"]).Value;

    private static DonationCause Published(Campaign fundraiser, DateTimeOffset now)
    {
        var cause = DonationCause.Open(
            DonationCauseId.From(Guid.NewGuid()), $"cause-{Guid.NewGuid():N}", fundraiser.Title, fundraiser.Summary,
            fundraiser.BeneficiaryType, fundraiser.OrganizerName, "GBP", now);
        cause.SetPresentation(null, null, fundraiser.Urgency, null, fundraiser.CoverImageReference, now);

        fundraiser.MoveTo(CampaignStatus.PendingReview, now).IsSuccess.Should().BeTrue();
        fundraiser.Publish(cause, now).IsSuccess.Should().BeTrue();

        return cause;
    }

    /// <summary>
    /// Every text and every picture on the kinds of row an erasure clears something from, by row and by field. Who
    /// last wrote to a row is not one of them.
    /// </summary>
    private Task<Dictionary<(string Field, string Row), string>> WordsAsync() =>
        Factory.ReadAsync(async db =>
        {
            await db.Set<FinancialAccount>().IgnoreQueryFilters().LoadAsync();
            await db.Set<Donation>().IgnoreQueryFilters().LoadAsync();
            await db.Set<CommunityContribution>().IgnoreQueryFilters().LoadAsync();
            await db.Set<Campaign>().IgnoreQueryFilters().LoadAsync();
            await db.Set<CampaignUpdate>().IgnoreQueryFilters().LoadAsync();
            await db.Set<DonationCause>().IgnoreQueryFilters().LoadAsync();
            await db.Set<Withdrawal>().IgnoreQueryFilters().LoadAsync();
            await db.Set<AdCampaign>().IgnoreQueryFilters().LoadAsync();

            return db.ChangeTracker.Entries()
                .Where(row => !row.Metadata.IsOwned())
                .SelectMany(row => row.Properties
                    .Where(field => field.Metadata.ClrType == typeof(string) || field.Metadata.ClrType == typeof(Guid?))
                    .Where(field => field.Metadata.Name is not ("CreatedBy" or "ModifiedBy"))
                    .Select(field => (
                        Field: $"{row.Metadata.ClrType.Name}.{field.Metadata.Name}",
                        Row: row.Property("Id").CurrentValue!.ToString()!,
                        Value: field.CurrentValue?.ToString() ?? string.Empty)))
                .ToDictionary(word => (word.Field, word.Row), word => word.Value);
        });

    private Task<FinancialAccount> AccountAsync(Person member) =>
        RowAsync<FinancialAccount>(row => row.OwnerId == member.Id);

    private Task<List<Wallet>> WalletsAsync(Person member) => RowsAsync<Wallet>(row => row.OwnerId == member.Id);

    private Task<Wallet> WalletAsync(Person member, WalletType walletType) =>
        RowAsync<Wallet>(row => row.OwnerId == member.Id && row.WalletType == walletType && row.Currency == "GBP");

    private async Task<Wallet> PlatformWalletAsync(WalletType walletType)
    {
        using var scope = Factory.Services.CreateScope();

        return (await scope.ServiceProvider.GetRequiredService<FinancialIdentityService>()
            .PlatformWalletAsync(walletType, "GBP"))!;
    }

    private Task<PaymentIntent> PaymentAsync(Guid id) =>
        RowAsync<PaymentIntent>(row => row.Id == PaymentIntentId.From(id));

    private async Task<T> RowAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which)
        where T : class =>
        (await RowsAsync(which)).Should().ContainSingle().Subject;

    private Task<List<T>> RowsAsync<T>(System.Linq.Expressions.Expression<Func<T, bool>> which)
        where T : class =>
        Factory.ReadAsync(db => db.Set<T>().IgnoreQueryFilters().AsNoTracking().Where(which).ToListAsync());

    private async Task InScopeAsync(Func<IServiceProvider, Task> act)
    {
        using var scope = Factory.Services.CreateScope();

        await act(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
