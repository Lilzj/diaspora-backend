using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Financial.Application.Operations;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Advertising;
using Diaspora.Modules.Financial.Domain.Credits;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Ledgers;
using Diaspora.Modules.Financial.Domain.Rewards;
using Diaspora.Modules.Financial.Domain.Subscriptions;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Confirmation = Diaspora.Modules.Trust.Domain.CommunityContribution;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PR 6's two providers, Financial and Trust, run by the platform's own account erasure on PostgreSQL (23 Dec 2026).
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's erasure can run them where the platform
/// runs. They lean on what the two databases do differently: a posting to the ledger, one report from each reporter in
/// a case, and reads that look for an address inside a line of a statement, for a name inside a decision on somebody
/// else's check and for a grant inside somebody else's points. They lean on the platform's order too: Trust takes the
/// files its checks name before Media is asked what is left. Skipped unless <see cref="PostgresTestDatabase"/> names a
/// migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class MoneyAndSafetyErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Money = "/api/v1/financial";
    private const string Fundraisers = "/api/v1/communities/campaigns";
    private const string Trust = "/api/v1/trust";
    private const string Organizations = "/api/v1/community-life/organizations";
    private const string Nobody = "Deleted member";

    private static readonly string[] Modules = ["Financial", "Trust"];

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public MoneyAndSafetyErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_both_providers_on_postgres_and_leaves_the_books_whole()
    {
        var (member, other, earlier) = (await PersonAsync(), await PersonAsync(), await PersonAsync());
        var money = await SeedMoneyAsync(member, other);
        var safety = await SeedSafetyAsync(member, other, earlier);
        await Factory.DrainOutboxAsync();
        var id = UserId.From(member.Id);

        // The download asks questions of its own. A module that could not answer them says so in one section.
        var download = (await Factory.ExportAccountAsync(member.Id)).Sections
            .Where(section => Modules.Contains(section.Module))
            .ToList();
        download.Select(section => section.DataSet).Should().NotContain("(unavailable)");
        foreach (var dataSet in new[] { "donations", "wallets", "fundraisers", "verifications", "reports you filed" })
        {
            download.Records(dataSet).Should().NotBeEmpty();
        }

        // One of the two who reported the same advert has left already.
        await Factory.DeletionDueAtAsync(earlier.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        (await EraseAsync(earlier.Id)).Failures.Should().NotContain(Modules);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.DrainOutboxAsync();
        var before = await BooksAsync(member.Id);
        AccountErasureReceipt preview;

        using (var scope = Factory.Services.CreateScope())
        {
            preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().PreviewAsync(member.Id);
        }

        preview.Failures.Should().NotContain(Modules,
            "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
        preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);

        var receipt = await EraseAsync(member.Id);

        receipt.Failures.Should().NotContain([.. Modules, "Media"],
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        foreach (var module in Modules)
        {
            Of(preview, module).ShouldMatchErasure(Of(receipt, module));
        }

        // What each of the reads that lean on a translation found.
        Of(receipt, "Financial").Result("wallet statement").Reason.Should().Contain("before December 2026");
        Of(receipt, "Financial").Outcome("decisions you made about other members' money")
            .Should().Be((ErasureOutcome.Retained, 1));
        Of(receipt, "Trust").Outcome("your name on decisions you made as staff")
            .Should().Be((ErasureOutcome.Anonymized, 1));
        Of(receipt, "Trust").Outcome("documents and selfies you sent to be verified")
            .Should().Be((ErasureOutcome.Deleted, 3));
        Of(receipt, "Media").Outcome("identity documents and selfies").Should().Be((ErasureOutcome.NothingHeld, 0),
            "a check named every one of them, so they had gone by then");

        await Factory.DrainOutboxAsync();

        // The books: every line is as it was, one posting gives the credit back, and both sides of each are equal.
        var after = await BooksAsync(member.Id);
        after.Lines.Should().Contain(before.Lines);
        after.References.Except(before.References).Should().Equal($"erasure:credit:{money.CreditWallet.Value:N}");
        after.Left.Should().OnlyContain(left => left == 0);

        await Factory.ReadAsync(async db =>
        {
            (await db.Set<FinancialAccount>().AsNoTracking().SingleAsync(row => row.OwnerId == member.Id))
                .Should().Match<FinancialAccount>(row =>
                    row.Status == FinancialAccountStatus.Closed && row.DisplayName == Nobody);
            (await db.Set<Wallet>().AsNoTracking().Where(row => row.OwnerId == member.Id).ToListAsync())
                .Should().HaveCount(4).And.OnlyContain(row =>
                    row.Status == WalletStatus.Closed && row.AvailableMinorUnits == 0);

            (await db.Set<RecurringDonation>().AsNoTracking().SingleAsync(row => row.DonorUserId == member.Id))
                .Status.Should().Be(RecurringDonationStatus.Cancelled);
            (await db.Set<Subscription>().AsNoTracking().SingleAsync(row => row.SubscriberUserId == member.Id))
                .Status.Should().Be(SubscriptionStatus.Cancelled);
            (await db.Set<Donation>().AsNoTracking().SingleAsync(row => row.Id == money.Gift)).Should().Match<Donation>(
                row => row.Status == GivingStatus.Completed && row.AmountMinorUnits == 1_000 && row.Message == null);
            (await db.Set<Campaign>().AsNoTracking().SingleAsync(row => row.Id == money.Fundraiser))
                .Should().Match<Campaign>(row => row.Status == CampaignStatus.Closed && row.OrganizerName == Nobody
                    && row.CoverImageReference == null);
            (await db.Set<AdCampaign>().AsNoTracking().SingleAsync(row => row.OwnerUserId == member.Id))
                .Should().Match<AdCampaign>(row => row.Status == AdCampaignStatus.Cancelled && row.Body == null);
            (await db.Set<PayoutDestination>().AsNoTracking().SingleAsync(row => row.OwnerUserId == member.Id))
                .Id.Should().Be(money.Awaited, "a payout is still on its way to it");
            (await db.Set<RewardAccount>().IgnoreQueryFilters().CountAsync(row => row.MemberUserId == member.Id))
                .Should().Be(0);

            return true;
        });

        // The checks: theirs are gone, and the one they asked for an organisation is still that organisation's.
        await Factory.ReadAsync(async db =>
        {
            var kept = (await db.Set<VerificationRequest>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
                    .Include(row => row.Documents).Include(row => row.Reviews)
                    .Where(row => row.UserId == id)
                    .ToListAsync())
                .Should().ContainSingle("every other one was about them, or was never granted").Subject;
            kept.Id.Should().Be(safety.Check);
            kept.HoldsWhatWasSent.Should().BeFalse();
            (await new VerificationRequestRepository(db).ListExpiredGrantsAsync(DateTimeOffset.UtcNow.AddDays(31), 500))
                .Select(row => row.Id).Should().Contain(safety.Check, "it is found on the day it runs out");

            (await db.Set<TrustProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id)).Should().Be(0);
            (await db.Set<ReputationProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id))
                .Should().Be(0);
            (await db.Set<TrustEvent>().IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.UserId == id))
                .IsMemberVisible.Should().BeFalse("only what staff wrote for each other is left");
            (await db.Set<Strike>().CountAsync(row => row.MemberId == id)).Should().Be(1);

            var appeal = await db.Set<Appeal>().AsNoTracking().SingleAsync(row => row.UserId == id);
            appeal.Status.Should().Be(AppealStatus.Withdrawn);
            appeal.EvidenceKeys.Should().BeEmpty();
            (await db.Set<ModerationItem>().AsNoTracking().SingleAsync(row => row.Id == safety.Removed))
                .Status.Should().Be(ModerationQueueStatus.Rejected, "the removal stands");

            // Two of the three who reported it have gone, in two erasures, and are still two.
            var reports = await db.Set<ModerationCaseReport>().AsNoTracking()
                .Where(row => row.ItemId == safety.Reported)
                .ToListAsync();
            reports.Select(row => row.ReporterId).Should().OnlyHaveUniqueItems().And.HaveCount(3);
            reports.Where(row => row.ReporterIsForgotten).Select(row => row.Detail)
                .Should().BeEquivalentTo("Asked me for a fee.", "Wanted a deposit first.");

            (await db.Set<Confirmation>().AsNoTracking().SingleAsync(row => row.ConfirmedByUserId == id))
                .Note.Should().BeNull();
            (await db.Set<Confirmation>().CountAsync(row => row.AuthorUserId == id)).Should().Be(0);
            (await db.Set<VerificationReview>().AsNoTracking().SingleAsync(row => row.ReviewerId == id))
                .Should().Match<VerificationReview>(row => row.DecidedByName == Nobody && row.Notes != null);

            return true;
        });

        (await DataAsync(await other.Client.GetAsync($"{Organizations}/{safety.Organisation}")))
            .GetProperty("isVerified").GetBoolean().Should().BeTrue("the badge was never the member's");

        // The files are out of the store, and Media has no row that would lead to one.
        foreach (var file in safety.Files)
        {
            (await ExistsAsync(file)).Should().BeFalse();
        }

        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters()
            .CountAsync(row => row.UploadedBy == id))).Should().Be(0);

        // What was published just before the account went arrives just after, and opens nothing.
        var footprint = await Factory.FootprintAsync(member.Id);
        await Factory.PublishFactsAsync(
            new UserPhoneVerifiedIntegrationEvent
            {
                UserId = member.Id,
                PhoneNumber = "+447700900123",
                VerifiedAt = DateTimeOffset.UtcNow
            },
            new VerificationApprovedIntegrationEvent
            {
                VerificationId = Guid.NewGuid(),
                UserId = member.Id,
                VerificationType = "Identity",
                Partial = false,
                ApprovedAt = DateTimeOffset.UtcNow
            },
            new RewardPointsGrantedIntegrationEvent
            {
                MemberUserId = member.Id,
                Points = 40,
                Source = "referral",
                GrantReference = $"late:{Guid.NewGuid():N}",
                GrantedAt = DateTimeOffset.UtcNow
            });
        await Factory.DrainOutboxAsync();
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);
        (await BooksAsync(member.Id)).Should().BeEquivalentTo(after);

        // The whole thing again, as a sweep that was interrupted would run it, finds only what is kept.
        var again = await EraseAsync(member.Id);
        again.Failures.Should().NotContain(Modules);
        again.Results.Where(result => Modules.Contains(result.Module)).Should().OnlyContain(result =>
            result.Outcome == ErasureOutcome.NothingHeld || result.Outcome == ErasureOutcome.Retained);
        (await BooksAsync(member.Id)).Should().BeEquivalentTo(after, "the credit went back once");
    }

    private static List<ErasureResult> Of(AccountErasureReceipt receipt, string module) =>
        receipt.Results.Where(result => result.Module == module).ToList();

    private async Task<AccountErasureReceipt> EraseAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        var receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member);

        // The caller's save, as the sweep makes it after the service returns.
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return receipt;
    }

    /// <summary>
    /// Every line on a member's statement, the reference of each posting it belongs to, and what is left of each
    /// posting once what it takes and what it gives are added up.
    /// </summary>
    private sealed record Books(Dictionary<Guid, string> Lines, List<string> References, List<long> Left);

    private Task<Books> BooksAsync(Guid member) =>
        Factory.ReadAsync(async db =>
        {
            var wallets = await db.Set<Wallet>()
                .Where(row => row.OwnerId == member)
                .Select(row => row.Id)
                .ToListAsync();
            var theirs = await db.Set<LedgerEntry>().AsNoTracking()
                .Where(row => wallets.Contains(row.WalletId))
                .ToListAsync();
            var postings = theirs.Select(row => row.TransactionId).Distinct().ToList();
            var both = await db.Set<LedgerEntry>().AsNoTracking()
                .Where(row => postings.Contains(row.TransactionId))
                .ToListAsync();

            return new Books(
                theirs.ToDictionary(
                    row => row.Id.Value,
                    row => $"{row.Direction} {row.AmountMinorUnits} {row.Currency} {row.BalanceAfterMinorUnits} "
                        + $"{row.Audit.Reason}"),
                await db.Set<FinancialTransaction>()
                    .Where(row => postings.Contains(row.Id))
                    .OrderBy(row => row.Id)
                    .Select(row => row.Reference ?? string.Empty)
                    .ToListAsync(),
                [.. both.GroupBy(row => row.TransactionId).Select(posting => posting.Sum(row =>
                    row.Direction == LedgerDirection.Credit ? row.AmountMinorUnits : -row.AmountMinorUnits))]);
        });

    // ── Money ────────────────────────────────────────────────────────────────────────────────

    private sealed record Purse(
        DonationId Gift, CampaignId Fundraiser, PayoutDestinationId Awaited, WalletId CreditWallet);

    /// <summary>
    /// What they gave, what they raised, what the platform gave them, where they are paid, and what is still running.
    /// </summary>
    private async Task<Purse> SeedMoneyAsync(Person member, Person other)
    {
        var (_, others) = await FundraiserAsync(other);
        var gift = await GiveAsync(member, others, 10m, "From Ama, with love.");
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Money}/donations", Gift(others, 10m, message: null, everyMonths: 1), JsonOptions));
        var (fundraiser, cause) = await FundraiserAsync(member);
        await GiveAsync(other, cause, 25m, "For the roof.");

        await InScopeAsync(async services =>
        {
            var issued = await services.GetRequiredService<CreditGrantIssuer>().IssueAsync(
                member.Id, Pounds(1_250), CreditKind.Compensation, "Sorry about the outage on 3 November.",
                expiresAt: null, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
            issued.IsSuccess.Should().BeTrue(issued.IsFailure ? issued.Error.Description : null);
        });

        // A line from before the ledger stopped naming addresses, and the money gone again.
        await MoveAsync(member, 400, "Withdrawal to Paypal ama.mensah@example.com");
        await MoveAsync(member, -400, "And back");

        var awaited = PayoutDestinationId.From(Guid.NewGuid());
        var creditWallet = await Factory.ReadAsync(db => db.Set<Wallet>()
            .Where(row => row.OwnerId == member.Id && row.WalletType == WalletType.Promotional && row.Currency == "GBP")
            .Select(row => row.Id)
            .SingleAsync());

        await InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<DiasporaDbContext>();
            var now = DateTimeOffset.UtcNow;
            var account = await db.Set<FinancialAccount>().AsNoTracking().SingleAsync(row => row.OwnerId == member.Id);
            var wallet = await db.Set<Wallet>().AsNoTracking().SingleAsync(row =>
                row.OwnerId == member.Id && row.WalletType == WalletType.Primary && row.Currency == "GBP");

            var paid = Destination(PayoutDestinationId.From(Guid.NewGuid()), "Paypal ama.mensah@example.com");
            var arrived = Payout(paid);
            arrived.MarkProcessing("paypal", "PAYOUT-1", now);
            arrived.MarkCompleted(now);
            var waiting = Destination(awaited, "Barclays ••••4417");

            var points = RewardAccount.Open(RewardAccountId.From(Guid.NewGuid()), member.Id, now);
            points.Grant(Guid.NewGuid(), 300, "goodwill", $"grant:{Guid.NewGuid():N}", now, Guid.NewGuid(), "Thanks.");
            var others = RewardAccount.Open(RewardAccountId.From(Guid.NewGuid()), Guid.NewGuid(), now);
            others.Grant(Guid.NewGuid(), 300, "goodwill", $"grant:{Guid.NewGuid():N}", now, member.Id, "Thanks.");

            var plan = SubscriptionPlan.Define(
                SubscriptionPlanId.From(Guid.NewGuid()), $"plus-{Guid.NewGuid():N}", "Plus", "More of everything.",
                SubscriptionTier.Premium, BillingInterval.Monthly, Pounds(700), now);

            var ad = AdCampaign.Draft(
                AdCampaignId.From(Guid.NewGuid()), member.Id, "Ama's winter sale", AdCampaignObjective.Traffic,
                Pounds(5_000), DateWindow.Create(now.AddMinutes(-5), now.AddDays(60))).Value;
            ad.SetCreative(Guid.NewGuid(), "Coats from Ama", "Come and see me at the market.", "Call Ama");
            ad.Submit(now).IsSuccess.Should().BeTrue();
            ad.MarkFunded(MonetizationPurchaseId.From(Guid.NewGuid())).IsSuccess.Should().BeTrue();
            ad.Approve(Guid.NewGuid(), "Fine.", now).IsSuccess.Should().BeTrue();
            ad.Activate(now).IsSuccess.Should().BeTrue();

            db.AddRange(
                paid, arrived, waiting, Payout(waiting), points, others, plan, ad,
                Subscription.Start(
                    SubscriptionId.From(Guid.NewGuid()), member.Id, account.Id, plan, now, Guid.NewGuid));

            PayoutDestination Destination(PayoutDestinationId id, string label)
            {
                var destination = PayoutDestination.Register(
                    id, member.Id, account.Id, PayoutDestinationKind.BankAccount, label, "GBP", now,
                    "test-settlement", "acct_1Q2w3E4r5T6y", "GB");
                destination.Verify(now);

                return destination;
            }

            Withdrawal Payout(PayoutDestination destination) =>
                Withdrawal.Request(
                    WithdrawalId.From(Guid.NewGuid()), member.Id, account.Id, wallet.Id, destination.Id,
                    destination.Label, Pounds(2_000), Pounds(100), now);
        });

        return new Purse(DonationId.From(gift), CampaignId.From(fundraiser), awaited, creditWallet);
    }

    private static async Task<(Guid Id, string Cause)> FundraiserAsync(Person organiser)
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
                    acceptedTerms = true
                },
                JsonOptions)))
            .GetProperty("campaignId").GetGuid();

        await DataAsync(await organiser.Client.PostAsJsonAsync($"{Fundraisers}/{id}/submit", new { }));
        var published = await DataAsync(await organiser.Client.PostAsJsonAsync($"{Fundraisers}/{id}/publish", new { }));

        return (id, published.GetProperty("causeCode").GetString()!);
    }

    private static object Gift(string cause, decimal amount, string? message, int? everyMonths = null) =>
        new
        {
            amount,
            currency = "GBP",
            causeCode = cause,
            message,
            methodKind = "Card",
            idempotencyKey = Guid.NewGuid().ToString("N"),
            recurringIntervalMonths = everyMonths
        };

    private static async Task<Guid> GiveAsync(Person donor, string cause, decimal amount, string message)
    {
        var gift = await DataAsync(await donor.Client.PostAsJsonAsync(
            $"{Money}/donations", Gift(cause, amount, message), JsonOptions));
        var payment = gift.GetProperty("payment").GetProperty("paymentIntentId").GetGuid();
        await DataAsync(await donor.Client.PostAsJsonAsync($"{Money}/payment-intents/{payment}/authorize", new { }));
        await DataAsync(await donor.Client.PostAsJsonAsync($"{Money}/payment-intents/{payment}/capture", new { }));

        return gift.GetProperty("donationId").GetGuid();
    }

    /// <summary>Moves money between the platform and a member's own wallet; a negative figure takes it back.</summary>
    private Task MoveAsync(Person member, long minorUnits, string description) =>
        InScopeAsync(async services =>
        {
            var clearing = (await services.GetRequiredService<FinancialIdentityService>()
                .PlatformWalletAsync(WalletType.Clearing, "GBP"))!;
            var theirs = await services.GetRequiredService<DiasporaDbContext>().Set<Wallet>().SingleAsync(row =>
                row.OwnerId == member.Id && row.WalletType == WalletType.Primary && row.Currency == "GBP");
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

    private static Diaspora.Modules.Financial.Domain.ValueObjects.Money Pounds(long minorUnits) =>
        Diaspora.Modules.Financial.Domain.ValueObjects.Money.FromMinorUnits(minorUnits, "GBP");

    // ── Checks, cases and what people said ───────────────────────────────────────────────────

    private sealed record Case(
        Guid Organisation,
        VerificationRequestId Check,
        ModerationItemId Removed,
        ModerationItemId Reported,
        IReadOnlyList<StorageLocation> Files);

    /// <summary>
    /// A check about them and one about an organisation somebody else runs, both approved; one never decided; what was
    /// reported about them and by them; and a decision they made while they were staff.
    /// </summary>
    private async Task<Case> SeedSafetyAsync(Person member, Person other, Person earlier)
    {
        var (_, moderator) = await SignInAsRoleAsync("Moderator");
        using var staff = Signed(moderator.Tokens.AccessToken);
        var (id, others, now) = (UserId.From(member.Id), UserId.From(other.Id), DateTimeOffset.UtcNow);

        var passport = await UploadAsync(member, "Passport.png", "verificationDocument");
        var selfie = await UploadAsync(member, "Selfie.png");
        var identity = (await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Trust}/verifications/identity",
            new
            {
                documentType = "Passport",
                issueCountry = "GH",
                documentNumber = "A12345678",
                documentReference = $"media:{passport}",
                selfieReference = $"media:{selfie}"
            },
            JsonOptions))).GetProperty("verificationId").GetGuid();
        await ApproveAsync(staff, identity);

        var organisation = await OrganisationAsync(other, member);
        var certificate = await UploadAsync(member, "Certificate.png");
        await SucceededAsync(await member.Client.PostAsJsonAsync(
            $"{Organizations}/{organisation}/verification",
            new { evidenceMediaIds = new[] { certificate } },
            JsonOptions));
        var check = await Factory.ReadAsync(async db => (await db.Set<Organization>().AsNoTracking()
            .SingleAsync(row => row.Id == OrganizationId.From(organisation))).TrustMark.VerificationId!.Value);
        await ApproveAsync(staff, check);
        await InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<DiasporaDbContext>();
            var granted = await db.Set<VerificationRequest>()
                .SingleAsync(row => row.Id == VerificationRequestId.From(check));
            db.Entry(granted).Property(nameof(VerificationRequest.ExpiresAt)).CurrentValue = now.AddDays(30);
        });

        var receipt = await UploadAsync(member, "Receipt.png");
        var undecided = VerificationRequest.Open(id, VerificationType.Business, now).WithSubject(
            "Business", Guid.NewGuid(), requestedBy: "Marketplace", metadata: "displayName=Mensah Fabrics");
        undecided.Queue(now);
        var decided = VerificationRequest.Open(others, VerificationType.Professional, now);
        decided.Queue(now);
        decided.Approve(id, "Amara Okafor", "On the register of nurses.", now);

        var (first, removed) = (UserId.New(), Advert(id));
        AddReport(removed, UserId.New(), "Said by somebody else.");
        removed.Assign(first, now);
        removed.Decide(
            first, ModerationOutcome.Remove, ModerationReasonCode.AsksForFees, "It asks for money first.", now);
        removed.CompleteSecondReview(UserId.New(), true, null, "It does ask for money.", now);
        removed.MarkAppealed(now);
        var appeal = Appeal.File(id, AppealType.Content, removed.Id.Value.ToString(), "The fee is refunded.", now);
        appeal.AttachEvidence($"media:{receipt}");

        var reported = Advert(others);
        AddReport(reported, id, "Asked me for a fee.");
        AddReport(reported, UserId.From(earlier.Id), "Wanted a deposit first.");
        AddReport(reported, UserId.New(), "The same again.");

        await SeedAsync(
            undecided, decided, removed, appeal, reported,
            Strike.Issue(id, removed.Id, ModerationAreas.Jobs, activeStrikes: 1, now),
            RiskSignal.VerificationRejected(id, Guid.NewGuid(), VerificationType.Identity, now),
            TrustEvent.Record(id, "note", "Only for staff", now, memberVisible: false),
            Confirmation.Record(id, others, "community-update", $"u-{Guid.NewGuid():N}", now, "GB", "I was there too."),
            Confirmation.Record(others, id, "community-update", $"u-{Guid.NewGuid():N}", now, "GB", "True."));

        return new Case(
            organisation, VerificationRequestId.From(check), removed.Id, reported.Id,
            await FilesAsync(passport, selfie, certificate, receipt));
    }

    private static ModerationItem Advert(UserId owner) =>
        ModerationItem.OpenForReports(
            ModerationContentTypes.Job, ModerationAreas.Jobs, Guid.NewGuid(), owner, "Care Assistant",
            DateTimeOffset.UtcNow);

    private static void AddReport(ModerationItem item, UserId by, string detail) =>
        item.AddReport(
            by, ModerationReasonCode.AsksForFees, "FeeRequested", detail, "jobs", Guid.NewGuid(),
            DateTimeOffset.UtcNow).Should().BeTrue();

    private async Task ApproveAsync(HttpClient staff, Guid check)
    {
        await SucceededAsync(await staff.PostAsJsonAsync(
            $"{Trust}/verifications/{check}/review",
            new { decision = "Approve", notes = "The documents check out." },
            JsonOptions));
        await Factory.DrainOutboxAsync();
    }

    /// <summary>An organisation one member founded and another helps to run.</summary>
    private static async Task<Guid> OrganisationAsync(Person founder, Person administrator)
    {
        var id = (await DataAsync(await founder.Client.PostAsJsonAsync(
            Organizations,
            new
            {
                name = $"Harbour Association {Guid.NewGuid():N}",
                summary = "A body for the PostgreSQL suite.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London"
            },
            JsonOptions))).GetProperty("organizationId").GetGuid();
        await SucceededAsync(await founder.Client.PostAsJsonAsync(
            $"{Organizations}/{id}/publish", new { }, JsonOptions));

        var membership = (await DataAsync(await founder.Client.PostAsJsonAsync(
            $"{Organizations}/{id}/members/invitations",
            new { memberUserId = administrator.Id, role = "Administrator" },
            JsonOptions))).GetProperty("membershipId").GetGuid();
        await SucceededAsync(await administrator.Client.PostAsJsonAsync(
            $"{Organizations}/{id}/members/{membership}/decision", new { approve = true }, JsonOptions));

        return id;
    }

    // ── Files ────────────────────────────────────────────────────────────────────────────────

    private static async Task<Guid> UploadAsync(Person person, string fileName, string kind = "image")
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(kind), "kind");

        return (await DataAsync(await person.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>Where each upload is stored, and that it is.</summary>
    private async Task<IReadOnlyList<StorageLocation>> FilesAsync(params Guid[] uploads)
    {
        var ids = uploads.Select(MediaId.From).ToList();
        var files = await Factory.ReadAsync(async db => (await db.Set<MediaAsset>().AsNoTracking()
                .Where(asset => ids.Contains(asset.Id))
                .ToListAsync())
            .ConvertAll(asset => asset.Location));

        files.Should().HaveCount(uploads.Length);

        foreach (var file in files)
        {
            (await ExistsAsync(file)).Should().BeTrue();
        }

        return files;
    }

    private Task<bool> ExistsAsync(StorageLocation file) =>
        Factory.Services.GetRequiredService<StorageProviderRegistry>()
            .Resolve(file.Provider).Value
            .ExistsAsync(file.Container, file.Key);

    // ── People and rows ──────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    /// <summary>A member who can be paid and can pay in pounds, besides the currency of where they live.</summary>
    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        await Factory.DrainOutboxAsync();
        await InScopeAsync(async services =>
        {
            var identities = services.GetRequiredService<FinancialIdentityService>();

            await identities.ActivateAsync(
                await identities.GetOrCreateAsync(auth.User.Id, FinancialAccountType.Personal, "GBP"));
        });

        return new Person(auth.User.Id, Signed(auth.Tokens.AccessToken));
    }

    private HttpClient Signed(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private async Task SeedAsync(params object[] rows)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        foreach (var row in rows)
        {
            // Written as history. Nobody is to act on it a second time.
            (row as IHasDomainEvents)?.ClearDomainEvents();
            db.Add(row);
        }

        await db.SaveChangesAsync();
    }

    private async Task InScopeAsync(Func<IServiceProvider, Task> act)
    {
        using var scope = Factory.Services.CreateScope();

        await act(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task SucceededAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(
            $"it should succeed, and got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        await SucceededAsync(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return document.RootElement.GetProperty("data").Clone();
    }
}
