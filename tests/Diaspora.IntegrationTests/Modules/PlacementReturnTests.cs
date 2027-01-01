using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Infrastructure.Hosting;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What becomes of the money when a promotion ends before its time (owner, 7 Nov 2026 and 1 Jan 2027). Staff are asked
/// to return all of it when the promotion had not begun. When it had, nobody is asked by itself, and whoever paid can
/// ask. One whose thing stays down by a decision of staff is forfeited, and an appeal that is upheld brings it back.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PlacementReturnTests : PromotedThingsTestBase
{
    private const string Trust = "/api/v1/trust";

    public PlacementReturnTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── What it promoted goes away ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("job", "is filled")]
    [InlineData("event", "is called off")]
    [InlineData("home", "is let")]
    [InlineData("item", "is sold")]
    [InlineData("item", "is deleted")]
    [InlineData("business", "is closed for good")]
    [InlineData("organisation", "is removed")]
    [InlineData("guide", "is removed")]
    public async Task Staff_are_asked_to_return_what_had_not_begun_when_its(string thing, string what)
    {
        var owner = await BuyerAsync();
        var promoted = await PublishAsync(owner, thing);
        var running = await BuyAndPayAsync(owner, promoted);
        var later = await BuyAndPayAsync(owner, promoted, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        var more = await RenewAsync(owner, later);
        await PayAsync(more);
        var unpaid = await BuyAsync(owner, promoted, startsAt: DateTimeOffset.UtcNow.AddDays(9));

        await LeaveAsync(owner, promoted, what);
        await Factory.DrainOutboxAsync();

        var asked = await AskedBackAsync(running, later, more, unpaid);
        asked.Should().BeEquivalentTo(
            [(later.Payment, later.MinorUnits, "NotDelivered"), (more.Payment, more.MinorUnits, "NotDelivered")]);
        (await PaymentsAsync(owner, running, later, more)).Should().Equal("Captured", "Captured", "Captured");

        await AgreeAsync(later.Payment);

        (await PaymentsAsync(owner, running, later)).Should().Equal("Captured", "Refunded");
    }

    /// <summary>News that is delivered twice asks once.</summary>
    [Fact]
    public async Task Staff_are_asked_once()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var later = await BuyAndPayAsync(seller, bicycle, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        await LeaveAsync(seller, bicycle, "is removed");
        await Factory.DrainOutboxAsync();

        await LeaveAsync(seller, bicycle, "is deleted");
        await Factory.DrainOutboxAsync();

        (await AskedBackAsync(later)).Should().ContainSingle();
    }

    /// <summary>Their list is a short one, so nobody who has waited longer may be missing from it.</summary>
    [Fact]
    public async Task Staff_see_first_whoever_has_waited_longest()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        await BuyAndPayAsync(seller, bicycle, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        await BuyAndPayAsync(seller, bicycle, startsAt: DateTimeOffset.UtcNow.AddDays(5));
        await LeaveAsync(seller, bicycle, "is removed");
        await Factory.DrainOutboxAsync();

        var waiting = (await Factory.ReadAsync(db => db.Set<RefundRequest>().AsNoTracking()
                .Where(request => request.Status == RefundRequestStatus.Requested).ToListAsync()))
            .OrderBy(request => request.RequestedAt).Select(request => request.RequestedAt).ToList();
        var shown = (await (await StaffAsync("Admin")).GetAsync($"{Financial}/operations/refund-requests?take=2"))
            .EnumerateArray().Select(row => row.GetProperty("requestedAt").GetDateTimeOffset());

        shown.Should().Equal(waiting.Take(2));
    }

    [Fact]
    public async Task Whoever_paid_for_one_that_had_begun_can_still_ask()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var running = await BuyAndPayAsync(seller, bicycle);
        await LeaveAsync(seller, bicycle, "is sold");
        await Factory.DrainOutboxAsync();
        (await AskedBackAsync(running)).Should().BeEmpty();

        await seller.SendAsync(
            $"{Financial}/payment-intents/{running.Payment}/refund-requests",
            new { reason = "NotDelivered", note = "It was sold within the hour." });

        (await AskedBackAsync(running)).Should().Equal((running.Payment, running.MinorUnits, "NotDelivered"));
    }

    /// <summary>Their things go with their account. What they paid can still go back to where it came from.</summary>
    [Fact]
    public async Task Staff_are_asked_for_somebody_who_has_left_as_well()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var later = await BuyAndPayAsync(seller, bicycle, startsAt: DateTimeOffset.UtcNow.AddDays(3));

        await Factory.DeletionDueAtAsync(seller.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.EraseAccountAsync(seller.Id);
        await Factory.EraseModuleAsync("Marketplace", seller.Id);
        await Factory.EraseModuleAsync("Financial", seller.Id);
        await Factory.DrainOutboxAsync();

        (await AskedBackAsync(later)).Should().Equal((later.Payment, later.MinorUnits, "NotDelivered"));

        await AgreeAsync(later.Payment);

        (await Factory.ReadAsync(db => db.Set<PaymentIntent>().AsNoTracking()
                .SingleAsync(row => row.Id == PaymentIntentId.From(later.Payment))))
            .Status.Should().Be(PaymentIntentStatus.Refunded);
    }

    /// <summary>What becomes of that money waits for what staff decide.</summary>
    [Fact]
    public async Task Nobody_is_asked_while_staff_look_into_what_is_promoted()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var later = await BuyAndPayAsync(seller, bicycle, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        await HideAsync(ModerationContentTypes.MarketplaceListing, bicycle);

        await LeaveAsync(seller, bicycle, "is deleted");
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(seller, later)).Should().Equal("Cancelled");
        (await AskedBackAsync(later)).Should().BeEmpty();
    }

    // ── What staff take down ────────────────────────────────────────────────────────────────

    /// <summary>Until the decision stands nothing is lost: it waits for two weeks, or for the appeal.</summary>
    [Theory]
    [InlineData("nobody appeals")]
    [InlineData("the appeal is refused")]
    public async Task A_promotion_goes_with_what_it_promotes_when_staff_take_that_down_and(string what)
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (running, later, paused, unpaid) = await PromoteAsync(seller, bicycle);
        var other = await BuyAndPayAsync(seller, lamp);
        var reported = await TakeDownAsync(bicycle);
        (await StatusesAsync(seller, running, later, paused, unpaid, other)).Should()
            .Equal("Paused", "Paused", "Paused", "Paused", "Active");

        if (what is "nobody appeals")
        {
            await CloseWindowAsync(reported);
        }
        else
        {
            await AppealAsync(seller, reported, upheld: false);
        }

        await Factory.DrainOutboxAsync();

        (await StatusesAsync(seller, running, later, paused, unpaid, other)).Should()
            .Equal("Cancelled", "Cancelled", "Cancelled", "Cancelled", "Active");
        (await PurchasesAsync(seller, running, later, paused, unpaid, other)).Should()
            .Equal("Completed", "Completed", "Completed", "Cancelled", "Completed");
        (await AskedBackAsync(running, later, paused, unpaid, other)).Should().BeEmpty();
        (await ToldAsync(seller)).Where(title => title.Contains("ended", StringComparison.Ordinal)).Should().Equal(
            "Your Boost has ended", "Your Boost has ended", "Your Boost has ended");
    }

    [Fact]
    public async Task A_promotion_comes_back_with_its_days_when_an_appeal_is_upheld()
    {
        var (seller, bicycle, _) = await SellerOfTwoAsync();
        var (running, later, paused, unpaid) = await PromoteAsync(seller, bicycle);
        var reported = await TakeDownAsync(bicycle);

        await AppealAsync(seller, reported, upheld: true);
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(seller, running, later, paused, unpaid)).Should()
            .Equal("Active", "Scheduled", "Paused", "Scheduled");
        (await DaysForwardAsync(bicycle)).Should().Be(7);
        (await AskedBackAsync(running, later, paused, unpaid)).Should().BeEmpty();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>One that runs, one for later, one that its buyer has paused, and one that is not paid for yet.</summary>
    private async Task<(BoughtPlacement Running, BoughtPlacement Later, BoughtPlacement Paused, BoughtPlacement Unpaid)>
        PromoteAsync(ListingPerson buyer, PromotedThing thing)
    {
        var running = await BuyAndPayAsync(buyer, thing);
        var later = await BuyAndPayAsync(buyer, thing, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        var paused = await BuyAndPayAsync(buyer, thing);
        await buyer.SendAsync($"{Financial}/placements/{paused.Id}/pause", new { });
        await Factory.DrainOutboxAsync();

        return (running, later, paused, await BuyAsync(buyer, thing));
    }

    /// <summary>What staff are asked to return of some payments, and why.</summary>
    private async Task<List<(Guid Payment, long MinorUnits, string Reason)>> AskedBackAsync(params BoughtPlacement[] bought) =>
    [
        .. (await Factory.RefundsAskedForAsync([.. bought.Select(one => one.Payment)]))
            .Select(request => (request.PaymentIntentId.Value, request.AmountMinorUnits, request.Reason.ToString()))
    ];

    private async Task AgreeAsync(Guid payment)
    {
        var staff = await StaffAsync("Admin");
        var request = (await Factory.RefundsAskedForAsync(payment)).Should().ContainSingle().Subject;

        await staff.SendAsync(
            $"{Financial}/operations/refund-requests/{request.Id.Value}/decide",
            new { approve = true });
        await Factory.DrainOutboxAsync();
    }

    /// <summary>One of the staff proposes it and another confirms it. Whoever it belongs to can appeal.</summary>
    private async Task<Guid> TakeDownAsync(PromotedThing thing)
    {
        const string why = "It belongs to somebody else.";
        var staff = await StaffAsync("Moderator");
        var reported = await staff.MakeAsync(
            $"{Trust}/moderation/cases",
            new { contentType = ModerationContentTypes.MarketplaceListing, contentId = thing.Id, reasonCode = "Impersonation", note = why },
            "itemId");
        await staff.SendAsync($"{Trust}/moderation/queue/{reported}/assign", new { });
        await staff.SendAsync(
            $"{Trust}/moderation/queue/{reported}/decision", new { outcome = "Remove", reasonCode = "Impersonation", note = why });
        await (await StaffAsync("Moderator")).SendAsync(
            $"{Trust}/moderation/queue/{reported}/second-review", new { confirm = true, note = "Checked with the owner of it." });
        await Factory.DrainOutboxAsync();

        return reported;
    }

    private async Task AppealAsync(ListingPerson owner, Guid reported, bool upheld)
    {
        var appeal = await owner.MakeAsync(
            $"{Trust}/appeals",
            new
            {
                type = "Content",
                targetId = reported.ToString(),
                reason = "I have the receipt for it, and can show that.",
                additionalDocuments = Array.Empty<string>(),
                correctionRequest = false
            },
            "appealId");
        await (await StaffAsync("Moderator")).SendAsync(
            $"{Trust}/appeals/{appeal}/review",
            new
            {
                decision = upheld ? "Approve" : "Reject",
                explanation = upheld ? "The receipt is genuine. It is back." : "The receipt is for another one. The decision stands."
            });
    }

    /// <summary>Two weeks have gone by, and the platform has looked since.</summary>
    private async Task CloseWindowAsync(Guid reported)
    {
        await Factory.ChangeAsync(async db =>
        {
            var item = await db.Set<ModerationItem>().SingleAsync(row => row.Id == ModerationItemId.From(reported));
            db.Entry(item).Property(nameof(ModerationItem.AppealDeadline)).CurrentValue = DateTimeOffset.UtcNow.AddMinutes(-1);
        });

        await Factory.Services.GetRequiredService<TrustConsequenceSweep>().RunOnceAsync(CancellationToken.None);
    }
}
