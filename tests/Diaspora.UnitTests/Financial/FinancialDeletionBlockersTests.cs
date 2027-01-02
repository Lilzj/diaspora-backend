using Diaspora.Modules.Financial.Application.Privacy;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Modules.Financial.Extensibility.Campaigns;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.UnitTests.Financial.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// The money a member must settle before their account can be deleted — 21 Dec 2026. Money they could
/// take out refuses the deletion; credit they could only spend here, and a fundraiser that is finished,
/// do not.
/// </summary>
public sealed class FinancialDeletionBlockersTests
{
    private static readonly DateTimeOffset Now = FinancialTestData.Now;

    private readonly Guid _member = Guid.NewGuid();
    private readonly List<Wallet> _wallets = [];
    private readonly List<RefundRequest> _refunds = [];
    private readonly List<RefundRequest> _askedBack = [];
    private readonly List<Campaign> _campaigns = [];
    private readonly Dictionary<DonationCauseId, DonationCause> _causes = [];
    private readonly HashSet<Guid> _runByNobodyElse = [];

    [Fact]
    public async Task Nothing_held_refuses_nothing()
    {
        _wallets.Add(Holding(WalletType.Primary, held: 0));

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Money_in_the_primary_wallet_refuses_the_deletion_and_says_how_much()
    {
        var wallet = Holding(WalletType.Primary, held: 2500);
        _wallets.Add(wallet);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("Financial");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.WalletBalance);
        blocker.SubjectId.Should().Be(wallet.Id.Value);
        blocker.Amount.Should().Be(25.00m);
        blocker.Currency.Should().Be("GBP");
        blocker.Description.Should().Be("Your GBP wallet holds 25.00 GBP. Withdraw or spend it first.");
    }

    [Fact]
    public async Task Money_still_arriving_counts_as_held()
    {
        // Converted reward points land pending, and are the member's once they clear.
        _wallets.Add(Holding(WalletType.Primary, held: 1200, bucket: LedgerBucket.Pending));

        (await FindAsync()).Should().ContainSingle().Which.Amount.Should().Be(12.00m);
    }

    [Fact]
    public async Task Promotional_credit_is_forfeited_and_refuses_nothing()
    {
        _wallets.Add(Holding(WalletType.Promotional, held: 5000));
        _wallets.Add(Holding(WalletType.Primary, held: 0));

        (await FindAsync()).Should().BeEmpty("credit that can only be spent here cannot be withdrawn");
    }

    /// <summary>Without the account there is no wallet to take the money from (1 Jan 2027).</summary>
    [Fact]
    public async Task Somebody_who_waits_for_money_that_the_member_was_paid_refuses_the_deletion()
    {
        var payment = PaymentIntentId.From(Guid.NewGuid());
        _askedBack.Add(RefundRequest.Raise(
            RefundRequestId.From(Guid.NewGuid()),
            payment,
            Guid.NewGuid(),
            Money.FromAmount(12.50m, "GBP"),
            RefundReason.NotDelivered,
            "It never came.",
            Now));

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Kind.Should().Be(AccountDeletionBlockerKind.PendingRefund);
        blocker.SubjectId.Should().Be(payment.Value, "that is where they give it back");
        blocker.Amount.Should().Be(12.50m);
        blocker.Description.Should().Be(
            "Somebody who paid you asks for 12.50 GBP back. Give it back, or wait until Diaspora has decided.");
    }

    [Fact]
    public async Task A_refund_waiting_for_an_answer_refuses_the_deletion()
    {
        _refunds.Add(RefundRequest.Raise(
            RefundRequestId.New(), PaymentIntentId.New(), _member, Money.FromAmount(12m, "GBP"),
            RefundReason.NotDelivered, "It never arrived.", Now));

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Kind.Should().Be(AccountDeletionBlockerKind.PendingRefund);
        blocker.Description.Should().Contain("12.00 GBP");
    }

    [Fact]
    public async Task A_running_fundraiser_holding_donations_refuses_the_deletion()
    {
        var campaign = Fundraiser(raised: 30_000, CampaignStatus.Active);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Kind.Should().Be(AccountDeletionBlockerKind.CampaignHoldingDonations);
        blocker.SubjectId.Should().Be(campaign.Id.Value);
        blocker.SubjectName.Should().Be(campaign.Title);
        blocker.Amount.Should().Be(300.00m);
    }

    [Theory]
    [InlineData(CampaignStatus.Closed)]
    [InlineData(CampaignStatus.Cancelled)]
    public async Task A_finished_fundraiser_refuses_nothing(CampaignStatus finished)
    {
        Fundraiser(raised: 30_000, finished);

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_fundraiser_that_raised_nothing_refuses_nothing()
    {
        Fundraiser(raised: 0, CampaignStatus.Active);

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Every_fundraiser_is_read_not_only_the_first_page()
    {
        // A page of finished fundraisers says nothing about the next one.
        for (var finished = 0; finished < 60; finished++)
        {
            Fundraiser(raised: 0, CampaignStatus.Active, createdAt: Now.AddMinutes(-finished));
        }

        var oldest = Fundraiser(raised: 500, CampaignStatus.Active, createdAt: Now.AddDays(-400));

        (await FindAsync()).Should().ContainSingle().Which.SubjectId.Should().Be(oldest.Id.Value);
    }

    [Fact]
    public async Task An_organisations_fundraiser_that_others_can_settle_refuses_nothing()
    {
        Fundraiser(raised: 30_000, CampaignStatus.Active, organization: Guid.NewGuid());

        (await FindAsync()).Should().BeEmpty("the money is for those who stay, whoever started the fundraiser");
    }

    [Fact]
    public async Task An_organisations_fundraiser_that_nobody_else_can_settle_refuses_whoever_started_it()
    {
        var organization = Guid.NewGuid();
        _runByNobodyElse.Add(organization);

        var campaign = Fundraiser(
            raised: 30_000, CampaignStatus.Active, organization: organization, organizer: Guid.NewGuid());
        Fundraiser(raised: 500, CampaignStatus.Active, organization: Guid.NewGuid(), organizer: Guid.NewGuid());

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Kind.Should().Be(AccountDeletionBlockerKind.CampaignHoldingDonations);
        blocker.SubjectId.Should().Be(campaign.Id.Value);
        blocker.Description.Should().Be(
            "Your organisation’s fundraiser “Help Ada travel home” still holds 300.00 GBP in donations. Settle the money and close it first.");
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync()
    {
        var wallets = Substitute.For<IWalletRepository>();
        wallets.ListByOwnerAsync(_member, Arg.Any<CancellationToken>()).Returns(_wallets.ToList());

        var withdrawals = Substitute.For<IWithdrawalRepository>();
        withdrawals.ListForUserAsync(default, default, default, default!, default, default)
            .ReturnsForAnyArgs(new List<Withdrawal>());

        var refunds = Substitute.For<IRefundRequestRepository>();
        refunds.ListUnsettledForUserAsync(_member, Arg.Any<CancellationToken>()).Returns(_refunds.ToList());
        refunds.ListOpenAgainstAsync(_member, FinancialAccountType.Personal, Arg.Any<CancellationToken>()).Returns(_askedBack.ToList());

        var campaigns = Substitute.For<ICampaignRepository>();
        campaigns.SearchAsync(default!, default).ReturnsForAnyArgs(call => Search(call.ArgAt<CampaignFilter>(0)));

        var causes = Substitute.For<IDonationCauseRepository>();
        causes.FindAsync(default!, default).ReturnsForAnyArgs(call =>
            Task.FromResult(_causes.GetValueOrDefault(call.ArgAt<DonationCauseId>(0))));

        var organizations = Substitute.For<ICampaignOrganizerAuthority>();
        organizations.FindRunByNobodyElseAsync(_member, Arg.Any<CancellationToken>()).Returns(_runByNobodyElse);

        return new FinancialDeletionBlockers(wallets, withdrawals, refunds, campaigns, causes, organizations)
            .FindAsync(_member);
    }

    /// <summary>
    /// The repository's own rules: the viewer's campaigns or an organisation's, newest first, from a moment back,
    /// less some.
    /// </summary>
    private Task<IReadOnlyList<Campaign>> Search(CampaignFilter filter)
    {
        filter.OrganizedByViewerOnly.Should().Be(filter.OrganizationId is null);
        filter.ViewerUserId.Should().Be(_member);

        IReadOnlyList<Campaign> page =
        [
            .. _campaigns
                .Where(campaign => filter.OrganizationId is { } organization
                    ? campaign.OrganizationId == organization
                    : campaign.OrganizerUserId == _member)
                .Where(campaign => filter.Before is not { } before || campaign.CreatedAt <= before)
                .Where(campaign => !filter.ExcludeIds.Contains(campaign.Id.Value))
                .OrderByDescending(campaign => campaign.CreatedAt)
                .Take(filter.Take)
        ];

        return Task.FromResult(page);
    }

    private Wallet Holding(WalletType type, long held, LedgerBucket bucket = LedgerBucket.Available)
    {
        var wallet = Wallet.Open(
            WalletId.New(), FinancialAccountId.New(), _member, FinancialAccountType.Personal, type, "GBP", Now);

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

    private Campaign Fundraiser(
        long raised,
        CampaignStatus status,
        DateTimeOffset? createdAt = null,
        Guid? organization = null,
        Guid? organizer = null)
    {
        var campaign = Campaign.Open(
            CampaignId.New(),
            organizer ?? _member,
            "Ada Nwosu",
            "Help Ada travel home",
            "A short summary of why.",
            "The whole story, at length.",
            CampaignCategory.Repatriation,
            BeneficiaryType.Member,
            "Ada Nwosu",
            "GBP",
            2,
            true,
            createdAt ?? Now,
            organization).Value;

        var cause = DonationCause.Open(
            DonationCauseId.New(), $"cause-{Guid.NewGuid():n}", "Help Ada travel home", "Why.",
            BeneficiaryType.Member, "Ada Nwosu", "GBP", Now);

        if (raised > 0)
        {
            cause.RecordDonation(Money.FromMinorUnits(raised, "GBP"), Now);
        }

        campaign.MoveTo(CampaignStatus.PendingReview, Now).IsSuccess.Should().BeTrue();
        campaign.Publish(cause, Now).IsSuccess.Should().BeTrue();

        if (status != CampaignStatus.Published)
        {
            if (status is not CampaignStatus.Closed and not CampaignStatus.Cancelled)
            {
                campaign.MoveTo(CampaignStatus.Active, Now).IsSuccess.Should().BeTrue();
            }

            campaign.MoveTo(status, Now).IsSuccess.Should().BeTrue();
        }

        _causes[cause.Id] = cause;
        _campaigns.Add(campaign);
        return campaign;
    }
}
