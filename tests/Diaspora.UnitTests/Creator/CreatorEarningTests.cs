using Diaspora.Modules.Creator.Contracts.V1.Responses;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Options;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Creator;

/// <summary>
/// What an earning is allowed to be, and what the configured rate does to a payment.
/// <para>
/// These are the rules a revenue dashboard is built on. Every one of them, wrong, produces a
/// plausible number rather than a failure — which is why they are pinned here rather than left to
/// be noticed by somebody reading their own income.
/// </para>
/// </summary>
public sealed class CreatorEarningTests
{
    private static readonly CreatorId Creator = CreatorId.From(Guid.NewGuid());
    private static readonly Guid User = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 9, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Transaction = Guid.NewGuid();

    private static Result<CreatorEarning> Record(long share, long gross) =>
        CreatorEarning.Record(
            Creator, User, CreatorEarningSource.Donation, share, gross, "GBP", 2,
            "donation.completed:abc", "donation", Guid.NewGuid(), Transaction, Now);

    // ── The share arithmetic ────────────────────────────────────────────────

    [Fact]
    public void A_donation_is_the_creators_in_full_by_default()
    {
        // The one rate seeded above zero, and the reason it is: a donation naming a beneficiary is
        // unambiguously theirs, and a platform cut nobody agreed would be invented here.
        var options = new CreatorRevenueShareOptions();

        options.ShareOf(5_000, CreatorEarningSource.Donation).Should().Be(5_000);
    }

    [Fact]
    public void Every_other_source_earns_nothing_until_somebody_sets_a_rate()
    {
        var options = new CreatorRevenueShareOptions();

        options.ShareOf(5_000, CreatorEarningSource.SponsoredContent).Should().Be(0);
        options.ShareOf(5_000, CreatorEarningSource.Subscription).Should().Be(0);
        options.ShareOf(5_000, CreatorEarningSource.Referral).Should().Be(0);
    }

    [Fact]
    public void The_share_rounds_down()
    {
        // 33.33% of 10 pence is 3.333 pence. Rounding towards the creator would have the platform
        // paying out marginally more than it took, once per earning, for ever.
        var options = new CreatorRevenueShareOptions { SponsoredContentBasisPoints = 3_333 };

        options.ShareOf(10, CreatorEarningSource.SponsoredContent).Should().Be(3);
    }

    [Fact]
    public void A_zero_gross_earns_zero_rather_than_throwing()
    {
        var options = new CreatorRevenueShareOptions();

        options.ShareOf(0, CreatorEarningSource.Donation).Should().Be(0);
        options.ShareOf(-100, CreatorEarningSource.Donation).Should().Be(0);
    }

    // ── What the aggregate refuses ──────────────────────────────────────────

    [Fact]
    public void A_share_larger_than_the_payment_is_refused()
    {
        // Only a misconfigured rate produces this, and it is refused rather than clamped: clamping
        // would quietly pay the configured amount while the dashboard showed the paid one.
        Record(share: 6_000, gross: 5_000).IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_zero_share_is_recorded_rather_than_dropped()
    {
        // The ordinary case for every source seeded at zero. Recording it is what lets a dashboard
        // show that something was attributed and carried no share, instead of showing nothing at all
        // and leaving a creator to wonder whether the platform noticed.
        var earning = Record(share: 0, gross: 5_000);

        earning.IsSuccess.Should().BeTrue();
        earning.Value.AmountMinorUnits.Should().Be(0);
        earning.Value.GrossMinorUnits.Should().Be(5_000);
    }

    [Fact]
    public void An_earning_keeps_the_ledger_transaction_that_settled_it()
    {
        // The join the register asked for, and the reason it cannot be derived inside this module:
        // an earning knows which content produced it, and only Financial knows which transaction
        // settled it. Carried in from the producing event and stored verbatim.
        Record(share: 100, gross: 100).Value.TransactionId.Should().Be(Transaction);
    }

    [Fact]
    public void An_earning_with_no_posting_behind_it_keeps_a_null_rather_than_inventing_one()
    {
        // A purchase can complete with no ledger posting — a zero-priced product, something the
        // platform granted. Null is the honest answer, and it is the one the revenue screen reads to
        // decide the row is not tappable. A fabricated reference would offer a link to a transaction
        // that does not exist, which is the defect this whole field was added to end.
        var earning = CreatorEarning.Record(
            Creator, User, CreatorEarningSource.SponsoredContent, 0, 2_500, "GBP", 2,
            "purchase.completed:def", "listing", Guid.NewGuid(), transactionId: null, Now);

        earning.IsSuccess.Should().BeTrue();
        earning.Value.TransactionId.Should().BeNull();
    }

    [Fact]
    public void An_earning_needs_the_reference_of_the_event_that_produced_it()
    {
        // The idempotency barrier. Without it a redelivered event pays twice.
        CreatorEarning.Record(
            Creator, User, CreatorEarningSource.Donation, 100, 100, "GBP", 2,
            sourceReference: "  ", "donation", Guid.NewGuid(), Transaction, Now)
            .IsFailure.Should().BeTrue();
    }

    [Fact]
    public void A_new_earning_is_pending_rather_than_available()
    {
        // The refund window. An earning available the instant a payment captures can be paid out and
        // then refunded, leaving the platform to recover money it has already sent.
        Record(share: 100, gross: 100).Value.State.Should().Be(CreatorEarningState.Pending);
    }

    // ── The lifecycle ───────────────────────────────────────────────────────

    [Fact]
    public void An_earning_clears_then_pays_out_in_order()
    {
        var earning = Record(share: 100, gross: 100).Value;
        var payout = Guid.NewGuid();

        earning.MakeAvailable(Now).IsSuccess.Should().BeTrue();
        earning.State.Should().Be(CreatorEarningState.Available);

        earning.AttachToPayout(payout).IsSuccess.Should().BeTrue();
        earning.State.Should().Be(CreatorEarningState.Processing);
        earning.PayoutId.Should().Be(payout);

        earning.MarkPaid(Now).IsSuccess.Should().BeTrue();
        earning.State.Should().Be(CreatorEarningState.Paid);
    }

    [Fact]
    public void A_pending_earning_cannot_be_paid_out()
    {
        // Out of order is the whole risk: a payout naming an earning that has not cleared is money
        // leaving before the refund window closes.
        var earning = Record(share: 100, gross: 100).Value;

        earning.AttachToPayout(Guid.NewGuid()).IsFailure.Should().BeTrue();
    }

    // ── When the payment goes back ──────────────────────────────────────────

    /// <summary>
    /// What is left of the payment is what counts, so a figure that is told again, or an older one that comes late,
    /// changes nothing.
    /// </summary>
    [Fact]
    public void The_share_goes_down_in_step_with_what_is_left_of_the_payment()
    {
        var earning = Record(share: 700, gross: 1_000).Value;

        earning.TakeBack(600, "Some of it went back.").Should().BeTrue();
        (earning.AmountMinorUnits, earning.GrossMinorUnits, earning.State).Should().Be(
            (420, 600, CreatorEarningState.Pending));

        earning.TakeBack(600, "Told again.").Should().BeFalse();
        earning.TakeBack(900, "An older one.").Should().BeFalse();
        (earning.AmountMinorUnits, earning.GrossMinorUnits, earning.StateReason).Should().Be(
            (420, 600, "Some of it went back."));
    }

    [Fact]
    public void A_share_of_what_is_left_rounds_down()
    {
        var earning = Record(share: 333, gross: 1_000).Value;

        earning.TakeBack(500, "Some of it went back.");

        earning.AmountMinorUnits.Should().Be(166);
    }

    /// <summary>The two sums are multiplied on the way, which does not fit in a long.</summary>
    [Fact]
    public void A_very_large_share_goes_down_as_exactly_as_a_small_one()
    {
        var earning = Record(share: 8_000_000_000_000, gross: 10_000_000_000_000).Value;

        earning.TakeBack(5_000_000_000_000, "Half of it went back.");

        earning.AmountMinorUnits.Should().Be(4_000_000_000_000);
    }

    [Fact]
    public void An_earning_whose_payment_is_all_gone_says_how_much_it_was()
    {
        var earning = Record(share: 700, gross: 1_000).Value;

        earning.TakeBack(0, "All of it went back.").Should().BeTrue();
        earning.TakeBack(0, "Told again.").Should().BeFalse();

        (earning.AmountMinorUnits, earning.GrossMinorUnits, earning.State, earning.StateReason).Should().Be(
            (700, 1_000, CreatorEarningState.Refunded, "All of it went back."));
        earning.MakeAvailable(Now).IsFailure.Should().BeTrue();
    }

    /// <summary>What has reached a creator is theirs. The owner decided that on 1 Jan 2027.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void An_earning_that_was_paid_out_stays_as_it_is(int steps)
    {
        var earning = Record(share: 700, gross: 1_000).Value;
        earning.MakeAvailable(Now);

        if (steps > 1)
        {
            earning.AttachToPayout(Guid.NewGuid());
        }

        if (steps > 2)
        {
            earning.MarkPaid(Now);
        }

        var state = earning.State;

        earning.TakeBack(0, "All of it went back.").Should().BeFalse();

        (earning.AmountMinorUnits, earning.State, earning.StateReason).Should().Be((700, state, null));
    }

    [Fact]
    public void An_earning_that_was_paid_out_still_says_why_it_was_less()
    {
        var earning = Record(share: 1_000, gross: 1_000).Value;

        earning.TakeBack(600, "Some of it went back.");
        earning.MakeAvailable(Now);

        CreatorEarningMapper.ToResponse(earning).StateReason.Should().Be("Some of it went back.");
    }

    // ── What it came from ───────────────────────────────────────────────────

    [Fact]
    public void What_an_earning_came_from_can_be_read_back()
    {
        var id = Guid.NewGuid();

        CreatorEarningReference.PaidFor(CreatorEarningReference.ForGift(id)).Should().Be(id);
        CreatorEarningReference.PaidFor(CreatorEarningReference.ForPurchase(id)).Should().Be(id);
        CreatorEarningReference.ForGift(id).Should().Be($"donation.completed:{id:N}", "earnings are kept under it");
        CreatorEarningReference.ForPurchase(id).Should().Be($"purchase.completed:{id:N}");
    }

    [Theory]
    [InlineData("referral.rewarded:0d9f3f8e7c3b4f6e9a3e0c5b7f1d2a44")]
    [InlineData("donation.completed:abc")]
    [InlineData("")]
    public void An_earning_that_nobody_paid_for_names_no_payment(string reference) =>
        CreatorEarningReference.PaidFor(reference).Should().BeNull();

    // -- What a window may and may not narrow ---------------------------------

    [Fact]
    public void The_source_label_is_the_platforms_word_for_it()
    {
        // Served rather than held by a screen, so four surfaces cannot disagree about what
        // `Sponsorship` is called and so the wording is translatable in one place.
        CreatorEarningMapper.LabelFor(CreatorEarningSource.SponsoredContent)
            .Should().Be("Sponsored content");

        CreatorEarningMapper.LabelFor(CreatorEarningSource.Donation).Should().Be("Donations");
    }

    [Fact]
    public void A_pending_earning_says_when_it_clears()
    {
        // The platform made the clearing rule, so the platform states the date. A client adding
        // days to a date it half-knows the rule for is a promise nobody checked.
        var earning = Record(share: 100, gross: 100).Value;

        var response = CreatorEarningMapper.ToResponse(earning, clearingDays: 30);

        response.AvailableAt.Should().Be(Now.AddDays(30));
    }

    [Fact]
    public void A_cleared_earning_has_no_clearing_date_left_to_state()
    {
        var earning = Record(share: 100, gross: 100).Value;
        earning.MakeAvailable(Now);

        CreatorEarningMapper.ToResponse(earning, clearingDays: 30).AvailableAt.Should().BeNull();
    }

    [Fact]
    public void An_earning_describes_itself_in_words()
    {
        // Composed from the source and the subject rather than stored, so it cannot drift from the
        // fields beside it.
        var donation = Record(share: 100, gross: 100).Value;

        CreatorEarningMapper.ToResponse(donation).Description.Should().Be("A donation");
    }
}
