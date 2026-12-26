using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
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

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Homes, things for sale, jobs, guides, services, organizations and events, published over HTTP by one person and
/// suggested to another who has nothing to do with them.
/// <para>
/// <b>Every page is checked for one that stays public</b>, so that a page without the one a test asks about
/// was really read.
/// </para>
/// </summary>
public abstract class ListingSuggestionsTestBase<TFactory> : IdentityTestCore<TFactory>
    where TFactory : CustomWebApplicationFactory, new()
{
    // What each kind is called where it is suggested, /api/v1/recommendations/{kind}.
    protected const string Homes = "housing";
    protected const string Listings = "marketplace";
    protected const string Jobs = "jobs";
    protected const string Guides = "guides";
    protected const string Services = "providers";
    protected const string Organizations = "organizations";
    protected const string Events = "events";

    protected const string FirstSummary = "Created by the integration suite.";
    protected const string FirstTown = "Harbour Town";

    private const string Life = "/api/v1/community-life";

    private static readonly Dictionary<string, (string Path, string Id, string ContentType, string Category)> Kinds = new()
    {
        [Homes] = ("/api/v1/housing/listings", "id", ModerationContentTypes.HousingListing, "apartment"),
        [Listings] = ("/api/v1/marketplace/listings", "listingId", ModerationContentTypes.MarketplaceListing, "bicycles"),
        [Jobs] = ("/api/v1/jobs", "jobId", ModerationContentTypes.Job, "healthcare"),
        [Guides] = ("/api/v1/guides", "guideId", ModerationContentTypes.Guide, "immigration"),
        [Services] = ("/api/v1/providers", "providerId", ModerationContentTypes.Provider, "food-restaurants"),
        [Organizations] = (
            $"{Life}/organizations", "organizationId", ModerationContentTypes.Organization, "cultural-association"),
        [Events] = ($"{Life}/events", "eventId", ModerationContentTypes.Event, "community-meeting")
    };

    protected ListingSuggestionsTestBase(TFactory factory) : base(factory) { }

    /// <summary>One that no other test in the same database uses, so that the pages stay short.</summary>
    protected abstract string Country { get; }

    protected static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Somebody who publishes one kind of thing, somebody who does not know them, and one that stays public.
    /// </summary>
    protected sealed record Scene(string Kind, HttpClient Owner, Guid? EmployerId, HttpClient Stranger)
    {
        public Thing? Beside { get; init; }

        /// <summary>Its jobs are a few days of work from this day on, and close when the work is over.</summary>
        public DateOnly WorkStarts { get; init; } = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);
    }

    /// <summary>What its owner says of it.</summary>
    protected sealed record Thing(string Kind, Guid Id, string Title)
    {
        public string? Summary { get; init; } = FirstSummary;

        public string? CityName { get; init; } = FirstTown;

        public string Category { get; init; } = Kinds[Kind].Category;
    }

    // ── Publishing ──────────────────────────────────────────────────────────────────────────

    protected async Task<Scene> SceneAsync(string kind)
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

    protected async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    protected async Task<Thing> PublishedAsync(Scene scene, string visibility = "Public")
    {
        var thing = await DraftAsync(scene, visibility);

        if (scene.Kind == Services)
        {
            await MoveAsync(scene, thing, "Active");

            return thing;
        }

        // A guide has nothing in it until it is edited, and a job is always created for everybody. An organization or
        // an event says who may see it when it is published.
        if (scene.Kind is not (Organizations or Events))
        {
            await ShowAsync(scene, thing, visibility);
        }

        await PublishAsync(scene, thing, visibility);

        return thing;
    }

    /// <summary>One that only its owner has seen.</summary>
    protected async Task<Thing> DraftAsync(Scene scene, string visibility = "Public")
    {
        var (path, id, _, _) = Kinds[scene.Kind];
        var thing = new Thing(scene.Kind, Guid.Empty, $"Test {Guid.NewGuid():N}");

        var created = await SendAsync(scene.Owner.PostAsJsonAsync(path, Details(scene, thing, visibility), JsonOptions));

        return thing with { Id = created.GetProperty(id).GetGuid() };
    }

    protected static async Task PublishAsync(Scene scene, Thing thing, string visibility = "Public") =>
        await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/publish", new { visibility }, JsonOptions));

    /// <summary>What its owner sends to create it, and to edit it. Each route leaves what it does not know.</summary>
    private object Details(Scene scene, Thing thing, string visibility) => thing.Kind switch
    {
        Homes => new
        {
            thing.Title,
            thing.Summary,
            thing.CityName,
            accommodationTypeKey = thing.Category,
            rentAmount = 900,
            currencyCode = "USD",
            rentPeriod = "PerMonth",
            bedrooms = 1,
            bathrooms = 1,
            countryCode = Country,
            media = new[] { new { mediaId = Guid.NewGuid(), role = "Cover" } }
        },
        Listings => new
        {
            thing.Title,
            thing.Summary,
            thing.CityName,
            description = "One owner, recently serviced.",
            categoryKey = thing.Category,
            listingType = "FixedPrice",
            condition = "Good",
            price = 90,
            currency = "USD",
            countryCode = Country,
            offersPickup = true,
            mediaIds = new[] { Guid.NewGuid() },
            visibility
        },
        Jobs => new
        {
            scene.EmployerId,
            thing.Title,
            thing.Summary,
            thing.CityName,
            description = "Full training is given, and the hours are regular.",
            categoryKey = thing.Category,
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = Country,
            workplaceType = "OnSite",
            postingMode = "Simple",
            startsOn = scene.WorkStarts,
            lengthAmount = 2,
            lengthUnit = "Days",
            visibility
        },
        Guides => new
        {
            thing.Title,
            thing.Summary,
            thing.CityName,
            categoryKey = thing.Category,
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
        Organizations => new
        {
            name = thing.Title,
            thing.Summary,
            thing.CityName,
            organizationTypeKey = thing.Category,
            countryCode = Country,
            mission = "To look after each other.",
            membershipPolicy = "Open",
            media = new[] { new { mediaId = Guid.NewGuid(), role = "Logo" } }
        },
        Events => new
        {
            thing.Title,
            thing.Summary,
            thing.CityName,
            categoryKey = thing.Category,
            countryCode = Country,
            startsAt = DateTimeOffset.UtcNow.AddDays(14),
            endsAt = DateTimeOffset.UtcNow.AddDays(14).AddHours(3),
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            requiresRsvp = true,
            media = new[] { new { mediaId = Guid.NewGuid(), role = "Cover" } }
        },
        _ => new
        {
            name = thing.Title,
            providerType = "Business",
            category = thing.Category,
            deliveryMode = "OnSite",
            countryCode = Country,
            thing.CityName,
            phone = "+447700900456"
        }
    };

    protected static string Page(Thing thing) => $"{Kinds[thing.Kind].Path}/{thing.Id}";

    /// <summary>What it is called in a page of search results.</summary>
    protected static string IdField(Thing thing) => Kinds[thing.Kind].Id;

    // ── What happens to it ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Saves all that its owner says of it, and who may see it. No route changes who may see a home once it is
    /// published, so the home itself is asked.
    /// </summary>
    protected async Task ShowAsync(Scene scene, Thing thing, string visibility)
    {
        if (thing.Kind != Homes)
        {
            await SendAsync(scene.Owner.PutAsJsonAsync(Page(thing), Details(scene, thing, visibility), JsonOptions));

            return;
        }

        await InScopeAsync<IHousingListingRepository>(async homes =>
        {
            var home = await homes.GetAsync(HousingListingId.From(thing.Id));

            home!.SetVisibility(Enum.Parse<HousingVisibility>(visibility), baseRevision: null)
                .IsSuccess.Should().BeTrue();
        });
    }

    /// <summary>Its owner moves a service to another status: Active, Paused or Closed.</summary>
    protected static async Task MoveAsync(Scene scene, Thing service, string status) =>
        await SendAsync(scene.Owner.PutAsJsonAsync($"{Page(service)}/status", new { status }, JsonOptions));

    /// <summary>What a decided moderation case does to it, without the report and the case before it.</summary>
    protected Task DecideAsync(Thing thing, ModerationOutcome outcome) =>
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

    /// <summary>Somebody who used a service says how it was.</summary>
    protected async Task ReviewAsync(Thing service) =>
        await SendAsync((await PersonAsync()).PostAsJsonAsync(
            $"{Page(service)}/reviews",
            new { rating = 5, title = "Excellent", body = "Prompt, fair and careful work." },
            JsonOptions));

    // ── What other people hear of it ────────────────────────────────────────────────────────

    protected async Task<RecommendationShape?> SuggestedAsync(Scene scene, Thing thing)
    {
        var suggestions = await SuggestionsAsync(scene, thing.Kind, Country);

        suggestions.Should().Contain(
            item => item.TargetId == scene.Beside!.Id && item.Title == scene.Beside.Title,
            "the page has to be one that things like it are on");

        return suggestions.SingleOrDefault(item => item.TargetId == thing.Id);
    }

    /// <summary>What somebody who has nothing to do with any of it is suggested in a country.</summary>
    protected async Task<IReadOnlyList<RecommendationShape>> SuggestionsAsync(
        Scene scene, string kind, string country)
    {
        await Factory.DrainOutboxAsync();

        return (await SendAsync(scene.Stranger.GetAsync(
                $"/api/v1/recommendations/{kind}?country={country}&limit=100&refresh=true")))
            .Deserialize<RecommendationPageShape>(JsonOptions)!.Items;
    }

    /// <summary>What Recommendations holds of it, shown to people or not, or null.</summary>
    protected Task<RecommendationCandidate?> EntryAsync(Thing thing) =>
        Factory.ReadAsync(database => database.Set<RecommendationCandidate>()
            .AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Target.TargetId == thing.Id));

    /// <summary>Saves a search for bicycles here that tells them of a new one at once.</summary>
    protected async Task WatchAsync(HttpClient person) =>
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
    protected async Task<List<string?>> AlertsAsync(HttpClient person)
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

    protected static async Task<JsonElement> SendAsync(Task<HttpResponseMessage> request)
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
