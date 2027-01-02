using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Financial.Domain.Policies;
using Diaspora.Modules.Financial.Domain.Purchases;
using Diaspora.Modules.Financial.Domain.Transactions;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Domain.Webhooks;
using Diaspora.Modules.Financial.Domain.Withdrawals;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>
/// What a provider says is kept to the length of the column it goes into (2 Jan 2027). A longer one failed the save on
/// PostgreSQL, and with it what the answer was about.
/// </summary>
public sealed class ProviderWordsTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 10, 12, 0, 0, TimeSpan.Zero);

    private static readonly Money Pounds = Money.FromAmount(10m, "GBP");

    private static readonly string Long = string.Concat(Enumerable.Repeat("no such account ", 200));

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("\0", null)]
    [InlineData("  Declined. ", "Declined.")]
    [InlineData("ten chars!", "ten chars!")]
    [InlineData("no such account", "no such")]
    [InlineData("write to ama@example.com", "write to")]
    [InlineData("abcdefghijklmnop", "abcdefghij")]
    [InlineData("a bcdefghijklmnop", "a bcdefghi")]
    [InlineData("De\0clined", "Declined")]
    public void It_keeps_the_start_in_whole_words(string? words, string? kept) =>
        ProviderWords.Kept(words, 10).Should().Be(kept);

    /// <summary>A character outside the first plane takes two places, and PostgreSQL refuses a half.</summary>
    [Fact]
    public void It_never_cuts_through_a_character() =>
        ProviderWords.Kept("abcdefghi\U0001F600xyz", 10).Should().Be("abcdefghi");

    [Fact]
    public void A_withdrawal_keeps_what_fits_of_every_answer()
    {
        var failed = Withdrawal();
        failed.MarkFailed(Long, Long, Now);
        Fits(failed.FailureCode, FinancialLimits.MaxCodeLength);
        Fits(failed.FailureMessage, FinancialLimits.MaxReasonLength);

        var waiting = Withdrawal();
        waiting.MarkProcessing("stripe", null, Now);
        waiting.RecordUnresolvedOutcome(Long, Long, Now);
        Fits(waiting.FailureCode, FinancialLimits.MaxCodeLength);
        Fits(waiting.FailureMessage, FinancialLimits.MaxReasonLength);

        waiting.MarkCompleted(Now, Long);
        Fits(waiting.SettlementReference, FinancialLimits.MaxReferenceLength);

        waiting.MarkReversed(Long, Long, Now);
        Fits(waiting.FailureCode, FinancialLimits.MaxCodeLength);
        Fits(waiting.FailureMessage, FinancialLimits.MaxReasonLength);
    }

    [Fact]
    public void A_payment_that_failed_keeps_what_fits()
    {
        var attempt = PaymentAttempt.Record(
            Guid.NewGuid(), 1, PaymentAttemptStatus.Failed, Now, "stripe", "pi_1", Long, Long);

        Fits(attempt.FailureCode, FinancialLimits.MaxCodeLength);
        Fits(attempt.FailureMessage, FinancialLimits.MaxReasonLength);
    }

    [Fact]
    public void Everything_that_was_to_be_paid_keeps_what_fits()
    {
        var payment = PaymentIntent.Create(
            PaymentIntentId.New(), Guid.NewGuid(), FinancialAccountId.New(), Pounds, PaymentMethodKind.Card, "A test", Now);
        payment.Fail(Guid.NewGuid(), Long, Long, isRetryable: false, Now);
        Fits(payment.FailureCode, FinancialLimits.MaxCodeLength);
        Fits(payment.FailureMessage, FinancialLimits.MaxReasonLength);

        var gift = Donation.Pledge(
            DonationId.New(), Guid.NewGuid(), isAnonymous: false, BeneficiaryType.Community, Pounds, "DON-1", Now);
        gift.Fail(Long, Now);

        var contribution = CommunityContribution.Monetary(
            CommunityContributionId.New(), ContributionFundId.New(), "roof", Guid.NewGuid(), isAnonymous: false, Pounds,
            "CON-1", Now);
        contribution.Fail(Long, Now);

        var purchase = MonetizationPurchase.Record(
            MonetizationPurchaseId.New(), Guid.NewGuid(), FinancialAccountId.New(), MonetizationProductId.New(),
            "marketplace.listing.boost.7d", MonetizationProductCategory.BoostedListing,
            SubjectReference.Create(MonetizationSubjectType.MarketplaceListing, Guid.NewGuid()), Pounds, Pounds, Now);
        purchase.Fail(Long, Now);

        var transaction = FinancialTransaction.Begin(
            TransactionId.New(), TransactionType.Payment, Pounds, "A test",
            AuditStamp.Create(FinancialActor.System("tests"), FinancialSource.System, "A test."), Now);
        transaction.Fail(Long, Now);

        foreach (var reason in new[]
                 {
                     gift.FailureReason, contribution.FailureReason, purchase.FailureReason, transaction.FailureReason
                 })
        {
            Fits(reason, FinancialLimits.MaxReasonLength);
        }
    }

    [Fact]
    public void A_standing_gift_keeps_what_fits()
    {
        var cause = DonationCause.Open(
            DonationCauseId.New(), "travel", "Help Ada travel home", "Why.", BeneficiaryType.Member, "Ada", "GBP", Now);
        var gift = RecurringDonation.Schedule(
            RecurringDonationId.New(), Guid.NewGuid(), cause, Pounds, 1, Now).Value;
        gift.RecordFailure(Long, 3, Now);

        Fits(gift.LastFailureReason, FinancialLimits.MaxReasonLength);
    }

    [Fact]
    public void Nothing_said_still_reads_as_a_failure()
    {
        var gift = Donation.Pledge(
            DonationId.New(), Guid.NewGuid(), isAnonymous: false, BeneficiaryType.Community, Pounds, "DON-2", Now);
        gift.Fail("  ", Now);

        gift.FailureReason.Should().Be("Failed.");
    }

    [Fact]
    public void A_callback_keeps_what_fits_of_its_detail()
    {
        var received = ProcessedWebhookEvent.Record(
            WebhookEventId.New(), "stripe", "evt_1", WebhookOutcome.Ignored, Now, detail: Long);

        Fits(received.Detail, FinancialLimits.MaxReasonLength);
    }

    private static void Fits(string? words, int longest)
    {
        words.Should().StartWith("no such account");
        words!.Length.Should().BeLessThanOrEqualTo(longest).And.BeGreaterThan(longest - 16);
    }

    private static Withdrawal Withdrawal() =>
        Diaspora.Modules.Financial.Domain.Withdrawals.Withdrawal.Request(
            WithdrawalId.New(),
            Guid.NewGuid(),
            FinancialAccountId.New(),
            WalletId.New(),
            PayoutDestinationId.New(),
            "Barclays \u2022\u2022\u2022\u20224417",
            Money.FromMinorUnits(10_000, "GBP"),
            Money.FromMinorUnits(0, "GBP"),
            Now);
}
