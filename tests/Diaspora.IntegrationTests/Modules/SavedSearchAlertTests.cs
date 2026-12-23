using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What reaches a member's inbox when their saved searches find something — 22 Dec 2026. The first alert
/// in any half hour arrived, and every other one was dropped as a repeat of it.
/// <para>
/// Each test watches a category of its own: the collection's database is shared, and a search another
/// test saved would find these listings too.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class SavedSearchAlertTests : PooledIdentityTestBase
{
    private const string SavedSearches = "/api/v1/automations/saved-searches";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _category = $"bicycles-{Guid.NewGuid():N}";

    public SavedSearchAlertTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Two_listings_that_one_search_finds_are_two_entries()
    {
        await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });

        await PublishAsync(Listing("Road bike", _category));
        await PublishAsync(Listing("Child's bicycle", _category));

        (await AlertsAsync()).Should().BeEquivalentTo(
        [
            new Alert("New match for Bicycles", "Road bike"),
            new Alert("New match for Bicycles", "Child's bicycle")
        ]);
    }

    [Fact]
    public async Task Two_searches_that_find_different_listings_are_two_entries()
    {
        var lamps = $"lamps-{Guid.NewGuid():N}";

        await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });
        await SaveSearchAsync("Lamps", new { category = lamps });

        await PublishAsync(Listing("Road bike", _category));
        await PublishAsync(Listing("Brass lamp", lamps));

        (await AlertsAsync()).Should().BeEquivalentTo(
        [
            new Alert("New match for Bicycles", "Road bike"),
            new Alert("New match for Lamps", "Brass lamp")
        ]);
    }

    /// <summary>
    /// The listing is the news, so the member hears about it once, from the search they saved first. Both
    /// searches count it.
    /// </summary>
    [Fact]
    public async Task One_listing_that_two_searches_find_is_one_entry_and_a_match_for_each()
    {
        await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });
        await SaveSearchAsync("Bicycles in Mauritius", new { category = _category, country = "MU" });

        await PublishAsync(Listing("Road bike", _category));

        (await AlertsAsync()).Should().Equal(new Alert("New match for Bicycles", "Road bike"));

        var searches = await DataAsync(await HttpClient.GetAsync(SavedSearches));

        searches.EnumerateArray().Select(search => search.GetProperty("newMatchCount").GetInt32())
            .Should().Equal(1, 1);
    }

    /// <summary>
    /// The outbox delivers at least once, at both steps: the listing reaches the saved searches again, and
    /// the alert reaches the notification module again.
    /// </summary>
    [Fact]
    public async Task One_match_delivered_twice_is_one_entry()
    {
        await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });

        // Nothing of a neighbour's ahead of it, so one pass delivers the listing and leaves its alert.
        await Factory.DrainOutboxAsync();

        var listing = Listing("Road bike", _category);
        await Factory.PublishFactsAsync(listing);
        await Factory.DispatchOnceAsync();
        var alert = await PendingAlertAsync(listing.ListingId);

        await Factory.DrainOutboxAsync();
        await DeliverAgainAsync(alert);
        await DeliverAgainAsync(listing);
        await Factory.DrainOutboxAsync();

        (await AlertsAsync()).Should().Equal(new Alert("New match for Bicycles", "Road bike"));
    }

    /// <summary>
    /// Something can be published for people with the link, or be held until staff have looked at it. Null is a
    /// message from before that was said.
    /// </summary>
    [Theory]
    [InlineData(null, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Only_what_anybody_could_find_is_sent(bool? isListedPublicly, bool isSent)
    {
        await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });
        await SaveSearchAsync("Homes", new { accommodationType = _category }, "housing");
        await SaveSearchAsync("Jobs", new { category = _category }, "jobs");

        await PublishAsync(Listing("Road bike", _category) with { IsListedPublicly = isListedPublicly });
        await PublishAsync(Home("Two rooms by the sea", _category) with { IsListedPublicly = isListedPublicly });
        await PublishAsync(Job("Bicycle mechanic", _category) with { IsListedPublicly = isListedPublicly });

        Alert[] everything =
        [
            new Alert("New match for Bicycles", "Road bike"),
            new Alert("New match for Homes", "Two rooms by the sea"),
            new Alert("New match for Jobs", "Bicycle mechanic")
        ];

        (await AlertsAsync()).Should().BeEquivalentTo(isSent ? everything : []);
    }

    /// <summary>It said that no match was ever announced, whatever the member had been sent.</summary>
    [Fact]
    public async Task The_data_export_says_that_a_match_was_announced()
    {
        var member = await SignInNewMemberAsync();
        await SaveSearchAsync("Bicycles", new { category = _category });

        await PublishAsync(Listing("Road bike", _category));

        var sections = await Factory.ExportModuleAsync("AutomationDefinition", member);

        sections.Records("saved searches").Should().ContainSingle()
            .Which["matches"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle().Which["notified"].Should().Be(true);
    }

    private async Task<Guid> SignInNewMemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        return auth.User.Id;
    }

    private async Task SaveSearchAsync(string name, object criteria, string subject = "marketplace") =>
        await DataAsync(await HttpClient.PostAsJsonAsync(
            SavedSearches,
            new
            {
                subject,
                name,
                criteria = JsonSerializer.Serialize(criteria, JsonOptions),
                alertsEnabled = true,
                alertFrequency = "instant",
                watchFor = new[] { "newMatch" }
            },
            JsonOptions));

    private async Task PublishAsync(IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await Factory.DrainOutboxAsync();
    }

    private async Task<AutomationDeliveryRequestedIntegrationEvent> PendingAlertAsync(Guid listingId)
    {
        var pending = await Factory.PendingOutboxAsync(
            typeof(AutomationDeliveryRequestedIntegrationEvent).FullName, limit: 500);

        return pending
            .Select(row => JsonSerializer.Deserialize<AutomationDeliveryRequestedIntegrationEvent>(row.Payload)!)
            .Should().ContainSingle(alert => alert.SubjectId == listingId.ToString("D")).Subject;
    }

    /// <summary>
    /// Hands a contract to its consumers a second time, as the outbox does when it cannot tell that the
    /// first delivery finished.
    /// </summary>
    private async Task DeliverAgainAsync<TFact>(TFact fact) where TFact : IIntegrationEvent
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher>()
            .Publish(new IntegrationEventNotification<TFact>(fact));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>The caller's saved-search alerts, as the inbox shows them.</summary>
    private async Task<List<Alert>> AlertsAsync()
    {
        var page = await DataAsync(await HttpClient.GetAsync("/api/v1/notifications?limit=50"));

        return
        [
            .. page.GetProperty("items").EnumerateArray()
                .Select(item => new Alert(
                    item.GetProperty("title").GetString()!, item.GetProperty("body").GetString()!))
                .Where(alert => alert.Title.StartsWith("New match for", StringComparison.Ordinal))
        ];
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data").Clone();
    }

    private static ListingPublishedIntegrationEvent Listing(string title, string category)
    {
        var id = Guid.NewGuid();

        return new ListingPublishedIntegrationEvent
        {
            ListingId = id,
            SellerId = Guid.NewGuid(),
            SellerName = "Rose Hill Cycles",
            SellerType = "Individual",
            IsSellerVerified = false,
            Title = title,
            Slug = $"listing-{id:N}",
            CategoryKey = category,
            Tags = [],
            ListingType = "Sale",
            Condition = "Used",
            IsPriceDisclosed = false,
            IsNegotiable = false,
            Quantity = 1,
            CountryCode = "MU",
            OffersPickup = true,
            OffersDelivery = false,
            OffersShipping = false,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        };
    }

    private static HousingPublishedIntegrationEvent Home(string title, string accommodationType)
    {
        var id = Guid.NewGuid();

        return new HousingPublishedIntegrationEvent
        {
            ListingId = id,
            LandlordId = Guid.NewGuid(),
            LandlordName = "Rose Hill Homes",
            LandlordKind = "Private",
            IsLandlordVerified = false,
            Title = title,
            Slug = $"home-{id:N}",
            AccommodationTypeKey = accommodationType,
            IsRentDisclosed = false,
            Bedrooms = 2,
            Bathrooms = 1m,
            FurnishedStatus = "Furnished",
            TotalUnits = 1,
            AcceptsShortStay = false,
            AcceptsLongStay = true,
            IsStudentFriendly = false,
            IsFamilyFriendly = true,
            IsSharedAccommodation = false,
            CountryCode = "MU",
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        };
    }

    private static JobPublishedIntegrationEvent Job(string title, string category)
    {
        var id = Guid.NewGuid();

        return new JobPublishedIntegrationEvent
        {
            JobId = id,
            EmployerId = Guid.NewGuid(),
            EmployerName = "Rose Hill Cycles",
            IsEmployerVerified = false,
            Title = title,
            Slug = $"job-{id:N}",
            CategoryKey = category,
            Tags = [],
            SkillKeys = [],
            CountryCode = "MU",
            WorkplaceType = "OnSite",
            JobType = "FullTime",
            ExperienceLevel = "Entry",
            OffersVisaSponsorship = false,
            OffersRelocationAssistance = false,
            IsSalaryDisclosed = false,
            VacancyCount = 1,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        };
    }

    private sealed record Alert(string Title, string Body);
}
