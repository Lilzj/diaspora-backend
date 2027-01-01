using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial;
using Diaspora.Modules.Financial.Domain.Catalog;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What is settled before a promotion is ordered (1 Jan 2027). It puts something in front of people, so people can find
/// it, and whoever orders it is somebody who looks after it. Nobody is asked to pay for one that could not start.
/// </summary>
[Collection(PlacementCollection.Name)]
public sealed class PlacementOrderTests : PromotedThingsTestBase
{
    public PlacementOrderTests(PlacementWebApplicationFactory factory) : base(factory) { }

    // ── Who ─────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("job")]
    [InlineData("event")]
    [InlineData("home")]
    [InlineData("item")]
    [InlineData("business")]
    [InlineData("organisation")]
    [InlineData("guide")]
    public async Task Whoever_put_it_up_can_promote_their(string thing)
    {
        var owner = await BuyerAsync();
        var member = await BuyerAsync();
        var promoted = await PublishAsync(owner, thing);

        await ShouldBeRefusedAsync(
            await OrderAsync(member, promoted), HttpStatusCode.Forbidden, FinancialErrorCodes.PlacementSubjectNotYours);
        await ShouldBeRefusedAsync(
            await OrderAsync(member, promoted with { Id = Guid.NewGuid() }),
            HttpStatusCode.Forbidden,
            FinancialErrorCodes.PlacementSubjectNotYours);
        (await member.GetAsync($"{Financial}/purchases")).EnumerateArray().Should().BeEmpty();

        var bought = await BuyAndPayAsync(owner, promoted);

        (await StatusesAsync(owner, bought)).Should().Equal("Active");
    }

    /// <summary>The same people who may change what it says.</summary>
    [Theory]
    [InlineData("business", "Editor", "Contributor")]
    [InlineData("job", "Recruiter", "Viewer")]
    [InlineData("organisation", "Administrator", "Organizer")]
    public async Task So_can_whoever_looks_after_it_with_them(string thing, string may, string mayNot)
    {
        var owner = await BuyerAsync();
        var helper = await BuyerAsync();
        var onlooker = await BuyerAsync();
        var promoted = await PublishAsync(owner, thing);
        await JoinAsync(owner, helper, promoted, may);
        await JoinAsync(owner, onlooker, promoted, mayNot);

        (await OrderAsync(helper, promoted)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRefusedAsync(
            await OrderAsync(onlooker, promoted), HttpStatusCode.Forbidden, FinancialErrorCodes.PlacementSubjectNotYours);
    }

    [Fact]
    public async Task An_event_of_an_organisation_is_promoted_by_its_organisers()
    {
        var owner = await BuyerAsync();
        var organiser = await BuyerAsync();
        var member = await BuyerAsync();
        var body = await PublishAsync(owner, "organisation");
        await JoinAsync(owner, organiser, body, "Organizer");
        await JoinAsync(owner, member, body, "Member");
        var supper = new PromotedThing(
            MonetizationSubjectType.Event,
            await owner.PublishEventAsync(PublishedThingsTestDriver.UniqueWords(), body.Id));

        (await OrderAsync(organiser, supper)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeRefusedAsync(
            await OrderAsync(member, supper), HttpStatusCode.Forbidden, FinancialErrorCodes.PlacementSubjectNotYours);
    }

    // ── When ────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("job")]
    [InlineData("event")]
    [InlineData("home")]
    [InlineData("item")]
    [InlineData("business")]
    [InlineData("organisation")]
    [InlineData("guide")]
    public async Task First_it_is_published_then_it_is_promoted_a(string thing)
    {
        var owner = await BuyerAsync();
        var written = await DraftAsync(owner, thing);

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, written), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectNotLive);

        await PutUpAsync(owner, written);

        (await OrderAsync(owner, written)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("job", "is filled")]
    [InlineData("job", "is removed")]
    [InlineData("event", "is called off")]
    [InlineData("event", "is removed")]
    [InlineData("event", "is over")]
    [InlineData("home", "is removed")]
    [InlineData("home", "is let")]
    [InlineData("item", "is removed")]
    [InlineData("item", "is sold")]
    [InlineData("business", "is closed for good")]
    [InlineData("organisation", "is removed")]
    [InlineData("guide", "is removed")]
    public async Task There_is_nothing_left_to_promote_once_a(string thing, string what)
    {
        var owner = await BuyerAsync();
        var gone = await PublishAsync(owner, thing);
        await LeaveAsync(owner, gone, what);

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, gone), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectOver);

        (await owner.GetAsync($"{Financial}/purchases")).EnumerateArray().Should().BeEmpty();
    }

    /// <summary>The platform looks every so often. What has run out since it looked last is not promoted either.</summary>
    [Theory]
    [InlineData("job", FinancialErrorCodes.PlacementSubjectOver)]
    [InlineData("event", FinancialErrorCodes.PlacementSubjectOver)]
    [InlineData("item", FinancialErrorCodes.PlacementSubjectNotLive)]
    public async Task Nor_once_its_last_day_has_passed_a(string thing, string refusal)
    {
        var owner = await BuyerAsync();
        var gone = await PublishAsync(owner, thing);
        await RunOutAsync(gone);

        await ShouldBeRefusedAsync(await OrderAsync(owner, gone), HttpStatusCode.Conflict, refusal);
    }

    /// <summary>It answers as if it had never been there, to whoever asks.</summary>
    [Theory]
    [InlineData("event")]
    [InlineData("home")]
    [InlineData("item")]
    [InlineData("organisation")]
    [InlineData("guide")]
    public async Task Nor_once_it_is_deleted_a(string thing)
    {
        var owner = await BuyerAsync();
        var gone = await PublishAsync(owner, thing);
        await LeaveAsync(owner, gone, "is deleted");

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, gone), HttpStatusCode.Forbidden, FinancialErrorCodes.PlacementSubjectNotYours);
    }

    /// <summary>A business that is closed for a while comes back, and a promotion of it would run while nobody finds it.</summary>
    [Fact]
    public async Task A_closed_business_is_promoted_again_once_it_has_opened()
    {
        var owner = await BuyerAsync();
        var kitchen = await PublishAsync(owner, "business");
        await ChangeBusinessAsync(owner, kitchen, "Closed");

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, kitchen), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectNotLive);

        await ChangeBusinessAsync(owner, kitchen, "Active");

        (await OrderAsync(owner, kitchen)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("job", ModerationContentTypes.Job)]
    [InlineData("event", ModerationContentTypes.Event)]
    [InlineData("home", ModerationContentTypes.HousingListing)]
    [InlineData("item", ModerationContentTypes.MarketplaceListing)]
    [InlineData("business", ModerationContentTypes.Provider)]
    [InlineData("organisation", ModerationContentTypes.Organization)]
    [InlineData("guide", ModerationContentTypes.Guide)]
    public async Task What_staff_look_into_is_promoted_once_it_is_back_a(string thing, string contentType)
    {
        var owner = await BuyerAsync();
        var hidden = await PublishAsync(owner, thing);
        var reported = await HideAsync(contentType, hidden);

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, hidden), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectNotLive);

        await PutBackAsync(owner, reported);

        (await OrderAsync(owner, hidden)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>Somebody who is barred keeps what they have put up, and nobody finds it until they may again.</summary>
    [Theory]
    [InlineData("job")]
    [InlineData("home")]
    [InlineData("item")]
    public async Task Whoever_may_offer_nothing_at_the_moment_does_not_promote_their(string thing)
    {
        var owner = await BuyerAsync();
        var offered = await PublishAsync(owner, thing);
        await BarAsync(offered, bar: true);

        await ShouldBeRefusedAsync(
            await OrderAsync(owner, offered), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectNotLive);

        await BarAsync(offered, bar: false);

        (await OrderAsync(owner, offered)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>A kind of thing that no module answers for cannot be promoted, whatever the catalogue says.</summary>
    [Fact]
    public async Task Every_promotion_on_sale_is_for_something_that_a_module_answers_for()
    {
        var sold = await Factory.ReadAsync(db => db.Set<MonetizationProduct>().AsNoTracking()
            .Where(product => product.PlacementKind != null)
            .Select(product => product.SubjectType)
            .Distinct()
            .ToListAsync());
        using var scope = Factory.Services.CreateScope();

        var answered = scope.ServiceProvider.GetServices<IPromotableSubjectSource>().Select(source => source.SubjectType);

        sold.Should().HaveCount(7);
        answered.Should().OnlyHaveUniqueItems().And.BeEquivalentTo(sold.Select(kind => kind.ToString()));
    }

    // ── More days ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task More_days_are_days_of_the_same_promotion()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var month = await BuyAndPayAsync(seller, bicycle, product: ItemMonth);

        (await OrderMoreDaysAsync(seller, month)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OrderMoreDaysAsync(seller, month, ItemMonth)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OrderMoreDaysAsync(seller, month, await FortnightAsync("Premium", 2.5m))).StatusCode
            .Should().Be(HttpStatusCode.OK, "it does the same, for fewer days");

        foreach (var other in new[]
                 {
                     "marketplace.listing.boost.7d",
                     "marketplace.listing.featured.7d",
                     "jobs.posting.boost.14d",
                     await FortnightAsync("Premium", 3m),
                     await FortnightAsync("Featured", 2.5m)
                 })
        {
            await ShouldBeRefusedAsync(
                await OrderMoreDaysAsync(seller, month, other),
                HttpStatusCode.Conflict,
                FinancialErrorCodes.PlacementNotRenewable);
        }
    }

    [Fact]
    public async Task More_days_are_for_something_that_is_still_there()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var lamp = new PromotedThing(MonetizationSubjectType.MarketplaceListing, await seller.ItemAsync("Lamp"));
        var (goes, stays) = await AgoAsync(
            TimeSpan.FromDays(8), async () => (await BuyAndPayAsync(seller, bicycle), await BuyAndPayAsync(seller, lamp)));
        await PlatformLooksAsync();
        await LeaveAsync(seller, bicycle, "is sold");
        await Factory.DrainOutboxAsync();

        await ShouldBeRefusedAsync(
            await OrderMoreDaysAsync(seller, goes), HttpStatusCode.Conflict, FinancialErrorCodes.PlacementSubjectOver);

        (await OrderMoreDaysAsync(seller, stays)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task More_days_are_for_somebody_who_still_looks_after_it()
    {
        var owner = await BuyerAsync();
        var left = await BuyerAsync();
        var stayed = await BuyerAsync();
        var kitchen = await PublishAsync(owner, "business");
        await JoinAsync(owner, left, kitchen, "Editor");
        await JoinAsync(owner, stayed, kitchen, "Editor");
        var (theirs, ours) = (await BuyAndPayAsync(left, kitchen), await BuyAndPayAsync(stayed, kitchen));

        await Factory.ChangeAsync(async db =>
            (await db.Set<Provider>().Include(row => row.Members).SingleAsync(row => row.Id == ProviderId.From(kitchen.Id)))
            .RemoveMember(UserId.From(left.Id), UserId.From(owner.Id))
            .IsSuccess.Should().BeTrue());

        await ShouldBeRefusedAsync(
            await OrderMoreDaysAsync(left, theirs), HttpStatusCode.Forbidden, FinancialErrorCodes.PlacementSubjectNotYours);

        (await OrderMoreDaysAsync(stayed, ours)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Once ────────────────────────────────────────────────────────────────────────────────

    /// <summary>Somebody whose connection was lost presses again, and the app sends what it sent before.</summary>
    [Fact]
    public async Task An_order_that_is_sent_again_is_the_same_order()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var key = Guid.NewGuid().ToString("N");

        var first = await BoughtAsync(await OrderAsync(seller, bicycle, key: key));
        var again = await BoughtAsync(await OrderAsync(seller, bicycle, key: key));
        await PayAsync(first);
        var afterPaying = await BoughtAsync(await OrderAsync(seller, bicycle, key: key));
        var another = await BoughtAsync(await OrderAsync(seller, bicycle));

        again.Should().Be(first);
        afterPaying.Should().Be(first);
        another.Should().NotBe(first);
        (await StatusesAsync(seller, first, another)).Should().Equal("Active", "Scheduled");
        (await seller.GetAsync($"{Financial}/purchases")).EnumerateArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task More_days_that_are_ordered_again_are_ordered_once()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var week = await BuyAndPayAsync(seller, bicycle);
        var key = Guid.NewGuid().ToString("N");

        var first = await BoughtAsync(await OrderMoreDaysAsync(seller, week, key: key));
        var again = await BoughtAsync(await OrderMoreDaysAsync(seller, week, key: key));

        again.Should().Be(first);
        again.Id.Should().Be(week.Id);
        again.Payment.Should().NotBe(week.Payment);
        (await seller.GetAsync($"{Financial}/purchases")).EnumerateArray().Should().HaveCount(2);
    }

    [Fact]
    public async Task The_key_of_one_order_is_not_taken_for_another()
    {
        var seller = await BuyerAsync();
        var bicycle = await PublishAsync(seller, "item");
        var lamp = new PromotedThing(MonetizationSubjectType.MarketplaceListing, await seller.ItemAsync("Lamp"));
        var key = Guid.NewGuid().ToString("N");
        var week = await BoughtAsync(await OrderAsync(seller, bicycle, key: key));
        await PayAsync(week);

        var keyOfMore = Guid.NewGuid().ToString("N");
        await PayAsync(await BoughtAsync(await OrderMoreDaysAsync(seller, week, key: keyOfMore)));

        foreach (var other in new[]
                 {
                     await OrderAsync(seller, lamp, key: key),
                     await OrderAsync(seller, bicycle, product: ItemMonth, key: key),
                     await OrderAsync(seller, bicycle, code: "FIFTH", key: key),
                     await OrderMoreDaysAsync(seller, week, key: key),
                     await OrderAsync(seller, bicycle, key: keyOfMore)
                 })
        {
            await ShouldBeRefusedAsync(other, HttpStatusCode.Conflict, FinancialErrorCodes.TransactionDuplicate);
        }

        (await PurchasesAsync(seller, week)).Should().Equal("Completed");
    }

    /// <summary>Staff offer a fortnight for something that is for sale. The month higher up in search is Premium, 2.5.</summary>
    private async Task<string> FortnightAsync(string kind, decimal weight)
    {
        var code = FormattableString.Invariant($"marketplace.listing.{kind.ToLowerInvariant()}-{weight * 10:0}.14d");
        var staff = await StaffAsync("Admin");

        await DataAsync(await staff.Client.PutAsJsonAsync(
            $"{Financial}/operations/catalog",
            new
            {
                code,
                name = $"{kind} for a fortnight",
                description = "Two weeks higher up in search.",
                category = "PremiumListing",
                subjectType = "MarketplaceListing",
                priceAmount = 14.99m,
                currency = "USD",
                durationDays = 14,
                placementKind = kind,
                priorityWeight = weight,
                activate = true
            },
            JsonOptions));

        return code;
    }
}
