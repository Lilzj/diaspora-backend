using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Knowledge.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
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
public sealed class ListingSuggestionsFollowSearchTests : IdentityTestBase<ListingHoldingWebApplicationFactory>
{
    // What each kind is called where it is suggested, /api/v1/recommendations/{kind}.
    private const string Homes = "housing";
    private const string Listings = "marketplace";
    private const string Jobs = "jobs";
    private const string Guides = "guides";
    private const string Services = "providers";

    private const string Country = "MV";
    private const string Summary = "Created by the integration suite.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly Dictionary<string, (string Path, string Id, string ContentType)> Kinds = new()
    {
        [Homes] = ("/api/v1/housing/listings", "id", ModerationContentTypes.HousingListing),
        [Listings] = ("/api/v1/marketplace/listings", "listingId", ModerationContentTypes.MarketplaceListing),
        [Jobs] = ("/api/v1/jobs", "jobId", ModerationContentTypes.Job),
        [Guides] = ("/api/v1/guides", "guideId", ModerationContentTypes.Guide),
        [Services] = ("/api/v1/providers", "providerId", ModerationContentTypes.Provider)
    };

    public ListingSuggestionsFollowSearchTests(ListingHoldingWebApplicationFactory factory) : base(factory) { }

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
            new { thing.Title, Summary, CategoryKey = category });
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
        await SendAsync((await PersonAsync()).PostAsJsonAsync(
            $"{Page(service)}/reviews",
            new { rating = 5, title = "Excellent", body = "Prompt, fair and careful work." },
            JsonOptions));

        (await SuggestedAsync(scene, service)).Should().BeNull();
        (await EntryAsync(service))!.EngagementCount.Should().Be(1);

        await DecideAsync(service, ModerationOutcome.Restore);
        (await SuggestedAsync(scene, service)).Should().NotBeNull();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Somebody who publishes one kind of thing, somebody who does not know them, and one that stays public.
    /// </summary>
    private sealed record Scene(string Kind, HttpClient Owner, Guid? EmployerId, HttpClient Stranger)
    {
        public Thing? Beside { get; init; }

        /// <summary>Its jobs are a few days of work from this day on, and close when the work is over.</summary>
        public DateOnly WorkStarts { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
    }

    private sealed record Thing(string Kind, Guid Id, string Title);

    private async Task<Scene> SceneAsync(string kind)
    {
        var owner = await PersonAsync();
        const string displayName = "The Integration Suite";

        var profile = kind switch
        {
            Homes => await SendAsync(owner.PostAsJsonAsync(
                "/api/v1/housing/landlords", new { displayName, kind = "Individual", countryCode = Country })),
            Listings => await SendAsync(owner.PostAsJsonAsync(
                "/api/v1/marketplace/sellers", new { displayName, kind = "Individual", countryCode = Country })),
            Jobs => await SendAsync(owner.PostAsJsonAsync(
                "/api/v1/jobs/employers", new { displayName, organizationType = "Company", countryCode = Country })),
            _ => default
        };

        var scene = new Scene(
            kind,
            owner,
            kind == Jobs ? profile.GetProperty("employerId").GetGuid() : null,
            await PersonAsync());

        return scene with { Beside = await PublishedAsync(scene) };
    }

    private async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    private async Task<Thing> PublishedAsync(Scene scene, string visibility = "Public")
    {
        var title = $"Test {Guid.NewGuid():N}";
        var (path, id, _) = Kinds[scene.Kind];

        var created = await SendAsync(scene.Owner.PostAsJsonAsync(path, Details(scene, title, visibility), JsonOptions));
        var thing = new Thing(scene.Kind, created.GetProperty(id).GetGuid(), title);

        if (scene.Kind == Services)
        {
            await SendAsync(scene.Owner.PutAsJsonAsync($"{Page(thing)}/status", new { status = "Active" }, JsonOptions));

            return thing;
        }

        // A guide has nothing in it until it is edited, and a job is always created for everybody.
        await ShowAsync(scene, thing, visibility);
        await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/publish", new { visibility }, JsonOptions));

        return thing;
    }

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

    /// <summary>What its owner sends to create it, and to edit it. Each route leaves what it does not know.</summary>
    private static object Details(Scene scene, string title, string visibility) => scene.Kind switch
    {
        Homes => new
        {
            title,
            summary = Summary,
            accommodationTypeKey = "apartment",
            rentAmount = 900,
            currencyCode = "USD",
            rentPeriod = "PerMonth",
            bedrooms = 1,
            bathrooms = 1,
            countryCode = Country,
            cityName = "Harbour Town",
            media = new[] { new { mediaId = Guid.NewGuid(), role = "Cover" } }
        },
        Listings => new
        {
            title,
            summary = Summary,
            description = "One owner, recently serviced.",
            categoryKey = "bicycles",
            listingType = "FixedPrice",
            condition = "Good",
            price = 90,
            currency = "USD",
            countryCode = Country,
            cityName = "Harbour Town",
            offersPickup = true,
            mediaIds = new[] { Guid.NewGuid() },
            visibility
        },
        Jobs => new
        {
            scene.EmployerId,
            title,
            summary = Summary,
            description = "Full training is given, and the hours are regular.",
            categoryKey = "healthcare",
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = Country,
            cityName = "Harbour Town",
            workplaceType = "OnSite",
            postingMode = "Simple",
            startsOn = scene.WorkStarts,
            lengthAmount = 2,
            lengthUnit = "Days",
            visibility
        },
        Guides => new
        {
            title,
            summary = Summary,
            categoryKey = "immigration",
            language = "en",
            countryCode = Country,
            visibility,
            sections = new[]
            {
                new
                {
                    sectionId = Guid.NewGuid(),
                    title = "What to do",
                    order = 0,
                    blocks = new[]
                    {
                        new
                        {
                            blockId = Guid.NewGuid(),
                            kind = "Markdown",
                            order = 0,
                            content = "Bring a passport and proof of address."
                        }
                    }
                }
            }
        },
        _ => new
        {
            name = title,
            providerType = "Business",
            category = "food-restaurants",
            countryCode = Country,
            cityName = "Harbour Town",
            phone = "+447700900456"
        }
    };

    private static string Page(Thing thing) => $"{Kinds[thing.Kind].Path}/{thing.Id}";

    /// <summary>No route changes who may see a home once it is published, so the home itself is asked.</summary>
    private async Task ShowAsync(Scene scene, Thing thing, string visibility)
    {
        if (thing.Kind != Homes)
        {
            await SendAsync(scene.Owner.PutAsJsonAsync(
                Page(thing), Details(scene, thing.Title, visibility), JsonOptions));

            return;
        }

        await InScopeAsync<IHousingListingRepository>(async homes =>
        {
            var home = await homes.GetAsync(HousingListingId.From(thing.Id));

            home!.SetVisibility(Enum.Parse<HousingVisibility>(visibility), baseRevision: null)
                .IsSuccess.Should().BeTrue();
        });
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

    /// <summary>What a decided moderation case does to it, without the report and the case before it.</summary>
    private Task DecideAsync(Thing thing, ModerationOutcome outcome) =>
        InScopeAsync<IEnumerable<IModerationTarget>>(async targets =>
        {
            var decided = await targets
                .Single(target => target.ContentType == Kinds[thing.Kind].ContentType)
                .ApplyAsync(
                    thing.Id,
                    outcome,
                    new ModerationActor(null, Guid.NewGuid(), ModerationReasonCode.Other, "Reported."));

            decided.IsSuccess.Should().BeTrue();
        });

    private async Task InScopeAsync<TService>(Func<TService, Task> act)
        where TService : notnull
    {
        using var scope = Factory.Services.CreateScope();

        await act(scope.ServiceProvider.GetRequiredService<TService>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static IIntegrationEvent Happened(Thing guide, string what)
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

    private static async Task WatchAsync(HttpClient person) =>
        await SendAsync(person.PostAsJsonAsync(
            "/api/v1/automations/saved-searches",
            new
            {
                subject = "marketplace",
                name = "Bicycles",
                criteria = JsonSerializer.Serialize(new { category = "bicycles", country = Country }, JsonOptions),
                alertsEnabled = true,
                alertFrequency = "instant",
                watchFor = new[] { "newMatch" }
            },
            JsonOptions));

    /// <summary>The listings that their saved search told them of.</summary>
    private async Task<List<string?>> AlertsAsync(HttpClient person)
    {
        await Factory.DrainOutboxAsync();

        var page = await SendAsync(person.GetAsync("/api/v1/notifications?limit=50"));

        return
        [
            .. page.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("title").GetString() == "New match for Bicycles")
                .Select(item => item.GetProperty("body").GetString())
        ];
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
            .Any(row => row.GetProperty(Kinds[thing.Kind].Id).GetGuid() == thing.Id);
    }

    private async Task<RecommendationShape?> SuggestedAsync(Scene scene, Thing thing)
    {
        await Factory.DrainOutboxAsync();

        var page = (await SendAsync(scene.Stranger.GetAsync(
                $"/api/v1/recommendations/{thing.Kind}?country={Country}&limit=100&refresh=true")))
            .Deserialize<RecommendationPageShape>(JsonOptions)!;

        page.Items.Should().Contain(
            item => item.TargetId == scene.Beside!.Id, "the page has to be one that things like it are on");

        return page.Items.SingleOrDefault(item => item.TargetId == thing.Id);
    }

    /// <summary>What Recommendations holds of it, shown to people or not, or null.</summary>
    private Task<RecommendationCandidate?> EntryAsync(Thing thing) =>
        Factory.ReadAsync(database => database.Set<RecommendationCandidate>()
            .AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Target.TargetId == thing.Id));

    private static async Task<JsonElement> SendAsync(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
