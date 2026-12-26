using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Infrastructure.Hosting;
using Diaspora.Modules.Financial.Domain.Enums;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A promotion ends with what it promotes, whether it is running, paused or still to start.
/// <para>
/// Somebody who had bought one for later, or had paused one, went on being told about a promotion of something that
/// nobody could find any more (24 Dec 2026).
/// </para>
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PlacementSubjectTests : PlacementTestBase
{
    private const string CommunityLife = "/api/v1/community-life";

    public PlacementSubjectTests(PlacementWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("job", "is filled")]
    [InlineData("job", "is removed")]
    [InlineData("event", "is called off")]
    [InlineData("event", "is removed")]
    [InlineData("event", "is deleted")]
    [InlineData("event", "is over")]
    [InlineData("home", "is removed")]
    [InlineData("home", "is deleted")]
    [InlineData("home", "is let")]
    [InlineData("item", "is removed")]
    [InlineData("item", "is deleted")]
    [InlineData("item", "is sold")]
    [InlineData("business", "is closed for good")]
    [InlineData("organisation", "is removed")]
    [InlineData("organisation", "is deleted")]
    [InlineData("guide", "is removed")]
    [InlineData("guide", "is deleted")]
    public async Task A_promotion_ends_when_its(string thing, string what)
    {
        var owner = await BuyerAsync();
        var other = await BuyerAsync();
        var goes = await PublishAsync(owner, thing);
        var stays = await PublishAsync(other, thing);
        var ended = await PromoteAsync(owner, goes);
        var running = await BuyAndPayAsync(other, stays);

        await LeaveAsync(owner, goes, what);
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(owner, ended)).Should().Equal("Cancelled", "Cancelled", "Cancelled", "Cancelled");
        (await PurchasesAsync(owner, ended)).Should().Equal("Completed", "Completed", "Completed", "Cancelled");
        (await PaymentsAsync(owner, ended[..3])).Should().Equal("Captured", "Captured", "Captured");
        (await StatusesAsync(other, running)).Should().Equal("Active");
    }

    /// <summary>It comes back, or its members still see it, and a promotion that has ended cannot be started again.</summary>
    [Theory]
    [InlineData("event", "goes back to a draft")]
    [InlineData("event", "is hidden by staff and put back")]
    [InlineData("business", "is closed and opens again")]
    [InlineData("organisation", "is for its members only")]
    [InlineData("organisation", "is hidden by staff and put back")]
    public async Task A_promotion_is_kept_when_its(string thing, string what)
    {
        var owner = await BuyerAsync();
        var promoted = await PublishAsync(owner, thing);
        var kept = await PromoteAsync(owner, promoted);

        await (what switch
        {
            "goes back to a draft" => Factory.DeliverAsync(new EventArchivedIntegrationEvent
            {
                CommunityEventId = promoted.Id,
                Slug = "supper",
                CurrentState = "Draft",
                IsModerationAction = false,
                ArchivedAt = DateTimeOffset.UtcNow
            }),
            "is closed and opens again" => CloseAndOpenAgainAsync(owner, promoted),
            "is for its members only" => owner.Client.PatchAsJsonAsync(
                $"{CommunityLife}/organizations/{promoted.Id}", new { visibility = "Private" }, JsonOptions),
            "is hidden by staff and put back" => HideAndPutBackAsync(owner, promoted),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way to be out of sight for a while.")
        });
        await Factory.DrainOutboxAsync();

        (await StatusesAsync(owner, kept)).Should().Equal("Active", "Scheduled", "Paused", "Scheduled");
    }

    [Fact]
    public async Task Whoever_paid_hears_once_what_became_of_each_promotion()
    {
        var owner = await BuyerAsync();
        var item = await PublishAsync(owner, "item");
        await PromoteAsync(owner, item);

        (await ToldAsync(owner)).Should().Equal("Your Boost is live", "Your Boost is live");

        await LeaveAsync(owner, item, "is removed");
        await Factory.DrainOutboxAsync();

        (await ToldAsync(owner)).Skip(2).Should().BeEquivalentTo(
            "Your Boost has finished", "Your Boost has finished", "Your Boost will not start");
    }

    /// <summary>Whoever had one that ran out can buy more days, and nobody is charged for them once it is gone.</summary>
    [Fact]
    public async Task More_days_that_are_not_paid_for_are_closed_with_what_they_were_for()
    {
        var (seller, bicycle, lamp) = await SellerOfTwoAsync();
        var (goes, stays) = await AgoAsync(
            TimeSpan.FromDays(8), async () => (await BuyAndPayAsync(seller, bicycle), await BuyAndPayAsync(seller, lamp)));
        await PlatformLooksAsync();
        var moreOfWhatGoes = await RenewAsync(seller, goes);
        var moreOfWhatStays = await RenewAsync(seller, stays);

        await LeaveAsync(seller, bicycle, "is removed");
        await Factory.DrainOutboxAsync();

        (await PurchasesAsync(seller, moreOfWhatGoes, moreOfWhatStays)).Should().Equal("Cancelled", "Pending");
        (await seller.PostAsync($"{Financial}/payment-intents/{moreOfWhatGoes.Payment}/authorize", new { }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        await PayAsync(moreOfWhatStays);

        (await StatusesAsync(seller, goes, stays)).Should().Equal("Expired", "Active");
    }

    private static async Task<PromotedThing> PublishAsync(ListingPerson owner, string thing)
    {
        var words = PublishedThingsTestDriver.UniqueWords();

        return thing switch
        {
            "job" => new PromotedThing(MonetizationSubjectType.Job, await owner.PublishJobAsync(words)),
            "event" => new PromotedThing(MonetizationSubjectType.Event, await owner.PublishEventAsync(words)),
            "home" => new PromotedThing(MonetizationSubjectType.HousingListing, await owner.PublishHomeAsync(words)),
            "item" => new PromotedThing(MonetizationSubjectType.MarketplaceListing, await owner.PublishListingAsync(words)),
            "business" => new PromotedThing(MonetizationSubjectType.Provider, await owner.PublishBusinessAsync(words)),
            "organisation" => new PromotedThing(
                MonetizationSubjectType.Organization, await owner.PublishOrganisationAsync(words)),
            "guide" => new PromotedThing(MonetizationSubjectType.Guide, await owner.PublishGuideAsync(words)),
            _ => throw new ArgumentOutOfRangeException(nameof(thing), thing, "Nobody can promote that.")
        };
    }

    /// <summary>One that runs, one for later, one that its buyer has paused, and one that is not paid for yet.</summary>
    private async Task<BoughtPlacement[]> PromoteAsync(ListingPerson buyer, PromotedThing thing)
    {
        await Factory.DrainOutboxAsync();

        var running = await BuyAndPayAsync(buyer, thing);
        var later = await BuyAndPayAsync(buyer, thing, startsAt: DateTimeOffset.UtcNow.AddDays(3));
        var paused = await BuyAndPayAsync(buyer, thing);
        await buyer.SendAsync($"{Financial}/placements/{paused.Id}/pause", new { });
        await Factory.DrainOutboxAsync();

        return [running, later, paused, await BuyAsync(buyer, thing)];
    }

    private async Task LeaveAsync(ListingPerson owner, PromotedThing thing, string what)
    {
        var at = thing.Kind switch
        {
            MonetizationSubjectType.Job => $"/api/v1/jobs/{thing.Id}",
            MonetizationSubjectType.Event => $"{CommunityLife}/events/{thing.Id}",
            MonetizationSubjectType.HousingListing => $"{Housing}/listings/{thing.Id}",
            MonetizationSubjectType.MarketplaceListing => $"{Marketplace}/listings/{thing.Id}",
            MonetizationSubjectType.Provider => $"/api/v1/providers/{thing.Id}",
            MonetizationSubjectType.Organization => $"{CommunityLife}/organizations/{thing.Id}",
            MonetizationSubjectType.Guide => $"/api/v1/guides/{thing.Id}",
            _ => throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "Nobody can promote that.")
        };

        await (what switch
        {
            "is removed" => owner.SendAsync($"{at}/archive", new { }),
            "is deleted" => DeleteAsync(owner, at),
            "is called off" => owner.SendAsync($"{at}/cancel", new { reason = "The hall is flooded." }),
            "is over" => TakePlaceAsync(thing.Id),
            "is filled" => owner.SendAsync($"{at}/close", new { outcome = "filled" }),
            "is let" => owner.SendAsync($"{at}/occupied", new { units = 1 }),
            "is sold" => (await BuyerAsync()).BuyItemAsync(owner, thing.Id),
            "is closed for good" => ChangeBusinessAsync(owner, thing, "Archived"),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way for that to go away.")
        });
    }

    private static async Task DeleteAsync(ListingPerson owner, string at) =>
        await DataAsync(await owner.Client.DeleteAsync(at));

    private static async Task ChangeBusinessAsync(ListingPerson owner, PromotedThing business, string status) =>
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"/api/v1/providers/{business.Id}/status", new { status }, JsonOptions));

    private static async Task CloseAndOpenAgainAsync(ListingPerson owner, PromotedThing business)
    {
        await ChangeBusinessAsync(owner, business, "Closed");
        await ChangeBusinessAsync(owner, business, "Active");
    }

    /// <summary>An event was yesterday, and the platform has looked since.</summary>
    private async Task TakePlaceAsync(Guid thing)
    {
        var id = CommunityEventId.From(thing);
        var began = DateTimeOffset.UtcNow.AddDays(-1);

        await Factory.ChangeAsync(async db =>
        {
            var held = await db.Set<CommunityEvent>().SingleAsync(row => row.Id == id);
            var schedule = held.Schedule.Reschedule(began, began.AddHours(3));

            held.Reschedule(schedule.Value, baseRevision: null, changedBy: null, began).IsSuccess.Should().BeTrue();
        });

        await Factory.Services.GetServices<IHostedService>().OfType<CommunityLifeLifecycleSweep>().Single().SweepAsync();
    }

    private async Task HideAndPutBackAsync(ListingPerson owner, PromotedThing thing)
    {
        var reported = await HideAsync(
            thing.Kind is MonetizationSubjectType.Event ? ModerationContentTypes.Event : ModerationContentTypes.Organization,
            thing);
        await PutBackAsync(owner, reported);
    }
}
