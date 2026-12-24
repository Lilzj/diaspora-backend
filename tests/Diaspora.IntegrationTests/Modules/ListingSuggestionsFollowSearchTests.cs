using System.Net.Http.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Knowledge.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The rule of <see cref="SuggestionsFollowSearchTests"/> for homes, things for sale, jobs, guides and
/// services: people are suggested what they could find by searching, and nothing else.
/// <para>
/// <b>Every page is checked for one that stays public</b>, so that a page without the one a test asks about
/// was really read. A host of its own, because one test needs a fraud check that holds a listing.
/// </para>
/// </summary>
public sealed class ListingSuggestionsFollowSearchTests :
    ListingSuggestionsTestBase<ListingHoldingWebApplicationFactory>,
    IClassFixture<ListingHoldingWebApplicationFactory>
{
    public ListingSuggestionsFollowSearchTests(ListingHoldingWebApplicationFactory factory) : base(factory) { }

    protected override string Country => "MV";

    // ── Closing and opening ─────────────────────────────────────────────────────────────────

    /// <summary>It comes back with the date it had: newer things go first, and it is no newer for this.</summary>
    [Theory]
    [InlineData(Homes)]
    [InlineData(Listings)]
    [InlineData(Jobs)]
    [InlineData(Guides)]
    public async Task What_staff_hide_is_not_suggested_until_they_put_it_back(string kind)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene);

        await ShouldBeFoundAndSuggestedAsync(scene, thing, true);
        var published = (await EntryAsync(thing))!.PublishedAt!.Value;

        await DecideAsync(thing, ModerationOutcome.HidePendingReview);
        await ShouldBeFoundAndSuggestedAsync(scene, thing, false);

        await DecideAsync(thing, ModerationOutcome.Restore);
        await ShouldBeFoundAndSuggestedAsync(scene, thing, true);
        (await EntryAsync(thing))!.PublishedAt.Should().BeCloseTo(published, TimeSpan.FromMilliseconds(1));
    }

    [Theory]
    [InlineData(Homes, "made unlisted")]
    [InlineData(Homes, "archived")]
    [InlineData(Homes, "deleted")]
    [InlineData(Listings, "made unlisted")]
    [InlineData(Listings, "archived")]
    [InlineData(Listings, "deleted")]
    [InlineData(Jobs, "made unlisted")]
    [InlineData(Jobs, "closed")]
    [InlineData(Guides, "made unlisted")]
    [InlineData(Guides, "archived")]
    [InlineData(Guides, "deleted")]
    public async Task What_its_owner_closes_is_not_suggested_until_they_open_it_again(string kind, string closed)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene);
        await ShouldBeFoundAndSuggestedAsync(scene, thing, true);

        await CloseAsync(scene, thing, closed);
        await ShouldBeFoundAndSuggestedAsync(scene, thing, false);

        await OpenAsync(scene, thing, closed);
        await ShouldBeFoundAndSuggestedAsync(scene, thing, true);
    }

    /// <summary>Published unlisted, it was never suggested, so everything a card shows has to come now.</summary>
    [Theory]
    [InlineData(Homes, "apartment")]
    [InlineData(Listings, "bicycles")]
    [InlineData(Jobs, "healthcare")]
    [InlineData(Guides, "immigration")]
    public async Task What_is_published_unlisted_is_suggested_once_it_is_opened(string kind, string category)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene, "Unlisted");

        await ShouldBeFoundAndSuggestedAsync(scene, thing, false);
        (await EntryAsync(thing)).Should().BeNull("nobody was told of it, so it leaves nothing behind");

        await ShowAsync(scene, thing, "Public");

        (await SuggestedAsync(scene, thing)).Should().BeEquivalentTo(
            new { thing.Title, thing.Summary, CategoryKey = category });
    }

    /// <summary>The fraud check runs in the request that publishes a listing.</summary>
    [Fact]
    public async Task A_listing_that_is_held_is_not_suggested_until_staff_clear_it()
    {
        var scene = await SceneAsync(Listings);
        var held = await HeldAsync(scene);

        await ShouldBeFoundAndSuggestedAsync(scene, held, false);

        await DecideAsync(held, ModerationOutcome.Restore);

        await ShouldBeFoundAndSuggestedAsync(scene, held, true);
    }

    /// <summary>To people whose saved search matches, it is news on the day staff clear it.</summary>
    [Fact]
    public async Task A_listing_that_is_held_is_sent_to_a_saved_search_once_staff_clear_it()
    {
        var scene = await SceneAsync(Listings);

        // The listing beside it was there before anybody watched, so its message has to arrive before that too.
        await Factory.DrainOutboxAsync();
        await WatchAsync(scene.Stranger);

        var held = await HeldAsync(scene);
        var other = await PublishedAsync(scene);

        (await AlertsAsync(scene.Stranger)).Should().Equal(other.Title);

        await DecideAsync(held, ModerationOutcome.Restore);

        (await AlertsAsync(scene.Stranger)).Should().BeEquivalentTo(other.Title, held.Title);
    }

    // ── What happens to it meanwhile ────────────────────────────────────────────────────────

    /// <summary>
    /// People with the link go on reading a guide, and an editor goes on arranging a country's page. What
    /// they do counts, and says nothing about who may hear of the guide.
    /// </summary>
    [Theory]
    [InlineData("read", 1_000, false)]
    [InlineData("featured", 0, true)]
    [InlineData("no longer featured", 0, false)]
    public async Task What_happens_to_a_hidden_guide_counts_and_does_not_suggest_it(
        string what, long readers, bool isFeatured)
    {
        var scene = await SceneAsync(Guides);
        var hidden = await PublishedAsync(scene);
        var unlisted = await PublishedAsync(scene, "Unlisted");
        await DecideAsync(hidden, ModerationOutcome.HidePendingReview);

        await Factory.PublishFactsAsync(Happened(hidden, what), Happened(unlisted, what));

        (await SuggestedAsync(scene, hidden)).Should().BeNull();
        (await EntryAsync(hidden)).Should().BeEquivalentTo(new { EngagementCount = readers, IsFeatured = isFeatured });
        (await EntryAsync(unlisted)).Should().BeNull();

        await DecideAsync(hidden, ModerationOutcome.Restore);
        (await SuggestedAsync(scene, hidden)).Should().NotBeNull();
    }

    /// <summary>
    /// People review a business after they used it, which can be after it was suspended. The review counts,
    /// and the business is suggested again when staff put it back.
    /// </summary>
    [Fact]
    public async Task A_review_does_not_suggest_a_suspended_service_and_staff_do()
    {
        var scene = await SceneAsync(Services);
        var service = await PublishedAsync(scene);
        (await SuggestedAsync(scene, service)).Should().NotBeNull();

        await DecideAsync(service, ModerationOutcome.HidePendingReview);
        await ReviewAsync(service);

        (await SuggestedAsync(scene, service)).Should().BeNull();
        (await EntryAsync(service))!.EngagementCount.Should().Be(1);

        await DecideAsync(service, ModerationOutcome.Restore);
        (await SuggestedAsync(scene, service)).Should().NotBeNull();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>A listing that the fraud check holds as it is published, so that staff have to look at it.</summary>
    private async Task<Thing> HeldAsync(Scene scene)
    {
        Factory.HoldsListings = true;

        try
        {
            return await PublishedAsync(scene);
        }
        finally
        {
            Factory.HoldsListings = false;
        }
    }

    private Task CloseAsync(Scene scene, Thing thing, string how) => how switch
    {
        "made unlisted" => ShowAsync(scene, thing, "Unlisted"),
        "closed" => SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/close", new { outcome = "withdrawn" }, JsonOptions)),
        "archived" => SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/archive", new { }, JsonOptions)),
        "deleted" => SendAsync(scene.Owner.DeleteAsync(Page(thing))),
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, "Not a way of closing it.")
    };

    /// <summary>
    /// A guide comes back from the archive as it was. A home or a listing is a draft until it is published. A job
    /// that was closed is open again once the work is on a later day.
    /// </summary>
    private async Task OpenAsync(Scene scene, Thing thing, string closed)
    {
        if (closed == "made unlisted")
        {
            await ShowAsync(scene, thing, "Public");

            return;
        }

        if (closed == "closed")
        {
            await ShowAsync(scene with { WorkStarts = scene.WorkStarts.AddDays(7) }, thing, "Public");

            return;
        }

        var route = thing.Kind == Guides && closed == "deleted" ? "undelete" : "restore";
        await SendAsync(scene.Owner.PostAsync($"{Page(thing)}/{route}", content: null));

        if (thing.Kind != Guides && closed == "archived")
        {
            await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/publish", new { }, JsonOptions));
        }
    }

    private IIntegrationEvent Happened(Thing guide, string what)
    {
        var now = DateTimeOffset.UtcNow;

        return what switch
        {
            "read" => new GuideViewMilestoneReachedIntegrationEvent
            {
                GuideId = guide.Id, TotalViews = 1_000, MilestoneAt = now
            },
            "featured" => new KnowledgeGuideFeaturedIntegrationEvent
            {
                GuideId = guide.Id, CountryCode = Country, Position = 1, ChangedBy = Guid.NewGuid(), ChangedAt = now
            },
            "no longer featured" => new KnowledgeGuideUnfeaturedIntegrationEvent
            {
                GuideId = guide.Id, CountryCode = Country, ChangedBy = Guid.NewGuid(), ChangedAt = now
            },
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not something that happens to a guide.")
        };
    }

    /// <summary>To somebody who does not know of it.</summary>
    private async Task ShouldBeFoundAndSuggestedAsync(Scene scene, Thing thing, bool expected)
    {
        (await SuggestedAsync(scene, thing) is not null).Should().Be(expected);
        (await IsFoundAsync(scene, thing)).Should().Be(expected);
    }

    private static async Task<bool> IsFoundAsync(Scene scene, Thing thing)
    {
        var page = await SendAsync(thing.Kind switch
        {
            Homes => scene.Stranger.GetAsync($"/api/v1/housing/search?query={Uri.EscapeDataString(thing.Title)}"),
            Listings => scene.Stranger.PostAsJsonAsync(
                "/api/v1/marketplace/search", new { text = thing.Title }, JsonOptions),
            Jobs => scene.Stranger.PostAsJsonAsync("/api/v1/jobs/search", new { query = thing.Title }, JsonOptions),
            Guides => scene.Stranger.GetAsync($"/api/v1/guides?query={Uri.EscapeDataString(thing.Title)}"),
            _ => throw new ArgumentOutOfRangeException(nameof(thing), thing.Kind, "Not searched for here.")
        });

        return page.GetProperty("items").EnumerateArray()
            .Any(row => row.GetProperty(IdField(thing)).GetGuid() == thing.Id);
    }
}
