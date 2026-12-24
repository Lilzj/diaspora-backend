using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// People are suggested what they could find by searching, and nothing else. Over HTTP, read by somebody
/// who has nothing to do with it.
/// <para>
/// Recommendations keeps its own copy of a title, a summary and a picture. It learns who may see them
/// only from what it is told, so every way of opening and closing something is tried here.
/// </para>
/// <para>
/// <b>Every page is checked for an event that stays public</b>, so that one without the event a test asks
/// about was really read. A country for each test keeps the page short.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class SuggestionsFollowSearchTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";
    private const string Suggestions = "/api/v1/recommendations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public SuggestionsFollowSearchTests(CustomWebApplicationFactory factory) : base(factory) =>
        factory.EnsureDatabaseCreated();

    // ── Publishing ──────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Public", true)]
    [InlineData("Unlisted", false)]
    [InlineData("MembersOnly", false)]
    public async Task An_event_is_suggested_only_if_anybody_can_find_it(string visibility, bool findable)
    {
        var scene = await SceneAsync("KI");
        var gathering = await PublishedAsync(scene, visibility);

        (await IsFoundAsync(scene, gathering)).Should().Be(findable);
        (await SuggestedAsync(scene, gathering) is not null).Should().Be(findable);
    }

    // ── Closing ─────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("made unlisted")]
    [InlineData("made private")]
    [InlineData("kept for members")]
    [InlineData("archived")]
    [InlineData("deleted")]
    [InlineData("hidden by staff")]
    public async Task An_event_that_people_can_no_longer_find_is_no_longer_suggested(string how)
    {
        var scene = await SceneAsync("PW");
        var gathering = await PublishedAsync(scene);

        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();

        await CloseAsync(scene, gathering, how);

        (await IsFoundAsync(scene, gathering)).Should().BeFalse();
        (await SuggestedAsync(scene, gathering)).Should().BeNull();
    }

    /// <summary>
    /// Somebody with the link can say that they are coming, and the organizer can go on editing. Neither
    /// says that anybody else may hear of it.
    /// </summary>
    [Theory]
    [InlineData("Unlisted")]
    [InlineData("Public")]
    public async Task What_happens_to_a_closed_event_does_not_suggest_it(string publishedAs)
    {
        var scene = await SceneAsync("TO");
        var gathering = await PublishedAsync(scene, publishedAs);

        await ShowAsync(scene, gathering, "Unlisted");
        await AcceptAsync(await PersonAsync(), gathering);
        await ChangeAsync(scene, gathering, new { title = $"{gathering.Title} again" });

        (await SuggestedAsync(scene, gathering)).Should().BeNull();
        (await EntryAsync(gathering) is not null).Should().Be(
            publishedAs == "Public", "an event that nobody was told of leaves nothing behind");
    }

    // ── Opening ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Published unlisted, it was never suggested, so everything a card shows has to come now.</summary>
    [Fact]
    public async Task Opening_an_unlisted_event_suggests_it()
    {
        var scene = await SceneAsync("WS");
        var gathering = await PublishedAsync(scene, "Unlisted");

        await ShowAsync(scene, gathering, "Public");

        (await SuggestedAsync(scene, gathering)).Should().BeEquivalentTo(
            new { gathering.Title, Summary, CategoryKey = Category });
    }

    /// <summary>It comes back with the date it had: newer things go first, and it is no newer for this.</summary>
    [Fact]
    public async Task Opening_an_event_again_suggests_it_again()
    {
        var scene = await SceneAsync("VU");
        var gathering = await PublishedAsync(scene);

        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();
        var published = (await EntryAsync(gathering))!.PublishedAt!.Value;

        await ShowAsync(scene, gathering, "Private");
        (await SuggestedAsync(scene, gathering)).Should().BeNull();

        await ShowAsync(scene, gathering, "Public");
        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();
        (await EntryAsync(gathering))!.PublishedAt.Should().BeCloseTo(published, TimeSpan.FromMilliseconds(1));
    }

    /// <summary>Staff can take a day to look at a report, and a festival can last longer than that.</summary>
    [Theory]
    [InlineData(EventStatus.Published)]
    [InlineData(EventStatus.InProgress)]
    public async Task An_event_that_staff_put_back_is_suggested_again(EventStatus status)
    {
        var scene = await SceneAsync("BT");
        var gathering = await PublishedAsync(scene);

        await StaffAsync(gathering, (communityEvent, now) => communityEvent.MoveTo(status, now));
        await StaffAsync(gathering, (communityEvent, now) => communityEvent.Hide("Reported.", null, now));
        (await SuggestedAsync(scene, gathering)).Should().BeNull();

        await StaffAsync(gathering, (communityEvent, now) => communityEvent.Clear(null, now));
        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();
    }

    // ── While it is open ────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Search shows an event until it ends. Moved to an earlier day, it must not be suggested until the day
    /// it was first meant to end.
    /// </summary>
    [Fact]
    public async Task A_new_name_and_a_new_date_reach_the_suggestion()
    {
        var scene = await SceneAsync("MH");
        var gathering = await PublishedAsync(scene);
        var title = $"Renamed {gathering.Title}";
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);

        await ChangeAsync(scene, gathering, new { title });
        await SendAsync(scene.Organizer.PostAsJsonAsync(
            $"{Page(gathering)}/schedule", new { startsAt, endsAt = startsAt.AddHours(2) }, JsonOptions));

        (await SuggestedAsync(scene, gathering))!.Title.Should().Be(title);
        (await EntryAsync(gathering))!.ExpiresAt.Should().BeCloseTo(startsAt.AddHours(2), TimeSpan.FromSeconds(1));
    }

    /// <summary>Newer things go first, and an event is no newer for being edited.</summary>
    [Fact]
    public async Task A_new_summary_a_new_category_and_a_new_place_reach_the_suggestion()
    {
        var scene = await SceneAsync("ST");
        var gathering = await PublishedAsync(scene);

        (await SuggestedAsync(scene, gathering)).Should().BeEquivalentTo(
            new { gathering.Title, Summary, CategoryKey = Category, Location = new { CityName = "Harbour Town" } });
        var published = (await EntryAsync(gathering))!;

        await ChangeAsync(scene, gathering, new { summary = "Now with music.", categoryKey = "cultural-celebration" });
        await SendAsync(scene.Organizer.PostAsJsonAsync(
            $"{Page(gathering)}/location",
            new { countryCode = scene.Country, cityName = "Hill Town", venue = new { name = "Library" } },
            JsonOptions));

        (await SuggestedAsync(scene, gathering)).Should().BeEquivalentTo(new
        {
            gathering.Title,
            Summary = "Now with music.",
            CategoryKey = "cultural-celebration",
            Location = new { CityName = "Hill Town" }
        });
        (await EntryAsync(gathering)).Should().BeEquivalentTo(new { published.PublishedAt, published.SourceUpdatedAt });
    }

    [Fact]
    public async Task Somebody_coming_makes_an_event_more_popular()
    {
        var scene = await SceneAsync("FM");
        var gathering = await PublishedAsync(scene);

        await AcceptAsync(await PersonAsync(), gathering);

        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();
        (await EntryAsync(gathering))!.EngagementCount.Should().Be(1);
    }

    // ── Organizations ───────────────────────────────────────────────────────────────────────

    /// <summary>The other ways of closing one are in <see cref="CommunityLifePrivateOrganizationTests"/>.</summary>
    [Fact]
    public async Task An_organization_that_staff_hide_is_not_suggested_until_they_put_it_back()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var hidden = await OrganizationAsync(owner, "SB");
        var beside = await OrganizationAsync(owner, "SB");

        (await SuggestedOrganizationsAsync(stranger, "SB")).Should().Contain([hidden, beside]);

        await StaffAsync(hidden, (organization, now) => organization.Hide("Reported.", null, now));
        (await SuggestedOrganizationsAsync(stranger, "SB")).Should().Contain(beside).And.NotContain(hidden);

        await StaffAsync(hidden, (organization, now) => organization.Clear(null, now));
        (await SuggestedOrganizationsAsync(stranger, "SB")).Should().Contain([hidden, beside]);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private const string Category = "community-meeting";
    private const string Summary = "An event created by the integration suite.";

    /// <summary>Somebody who holds events, somebody who does not know them, and an event that stays public.</summary>
    private sealed record Scene(string Country, HttpClient Organizer, HttpClient Stranger, Gathering Beside);

    private sealed record Gathering(Guid Id, string Title);

    private async Task<Scene> SceneAsync(string country)
    {
        var organizer = await PersonAsync();

        return new Scene(
            country, organizer, await PersonAsync(), await PublishedAsync(organizer, country, "Public"));
    }

    private async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    private static Task<Gathering> PublishedAsync(Scene scene, string visibility = "Public") =>
        PublishedAsync(scene.Organizer, scene.Country, visibility);

    /// <summary>An organization's event, because only one of those can be kept for its members.</summary>
    private static async Task<Gathering> PublishedAsync(HttpClient organizer, string country, string visibility)
    {
        var title = $"Test Gathering {Guid.NewGuid():N}";
        var startsAt = DateTimeOffset.UtcNow.AddDays(14);

        var created = await SendAsync(organizer.PostAsJsonAsync(
            $"{Root}/events",
            new
            {
                title,
                summary = Summary,
                categoryKey = Category,
                organizationId = await OrganizationAsync(organizer, country),
                startsAt,
                endsAt = startsAt.AddHours(3),
                countryCode = country,
                cityName = "Harbour Town",
                requiresRsvp = true,
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" }
            },
            JsonOptions));

        var gathering = new Gathering(created.GetProperty("eventId").GetGuid(), title);

        await SendAsync(organizer.PostAsJsonAsync($"{Page(gathering)}/publish", new { visibility }, JsonOptions));

        return gathering;
    }

    private static async Task<Guid> OrganizationAsync(HttpClient owner, string country)
    {
        var created = await SendAsync(owner.PostAsJsonAsync(
            $"{Root}/organizations",
            new
            {
                name = $"Test Association {Guid.NewGuid():N}",
                summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association",
                countryCode = country,
                cityName = "Harbour Town",
                mission = "To look after each other.",
                membershipPolicy = "Open"
            },
            JsonOptions));

        var organizationId = created.GetProperty("organizationId").GetGuid();

        await SendAsync(owner.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/publish", new { }, JsonOptions));

        return organizationId;
    }

    private static string Page(Gathering gathering) => $"{Root}/events/{gathering.Id}";

    private Task CloseAsync(Scene scene, Gathering gathering, string how) => how switch
    {
        "made unlisted" => ShowAsync(scene, gathering, "Unlisted"),
        "made private" => ShowAsync(scene, gathering, "Private"),
        "kept for members" => ShowAsync(scene, gathering, "MembersOnly"),
        "archived" => SendAsync(scene.Organizer.PostAsJsonAsync($"{Page(gathering)}/archive", new { }, JsonOptions)),
        "deleted" => SendAsync(scene.Organizer.DeleteAsync(Page(gathering))),
        "hidden by staff" => StaffAsync(
            gathering, (communityEvent, now) => communityEvent.Hide("Reported.", null, now)),
        _ => throw new ArgumentOutOfRangeException(nameof(how), how, "Not a way of closing an event.")
    };

    private static Task ShowAsync(Scene scene, Gathering gathering, string visibility) =>
        ChangeAsync(scene, gathering, new { visibility });

    private static async Task ChangeAsync(Scene scene, Gathering gathering, object change) =>
        await SendAsync(scene.Organizer.PatchAsJsonAsync(Page(gathering), change, JsonOptions));

    private static async Task AcceptAsync(HttpClient person, Gathering gathering) =>
        await SendAsync(person.PutAsJsonAsync(
            $"{Page(gathering)}/rsvp", new { status = "Going", partySize = 1 }, JsonOptions));

    /// <summary>What a decision by staff does to an event, without the report and the case before it.</summary>
    private Task StaffAsync(Gathering gathering, Action<CommunityEvent, DateTimeOffset> decide) =>
        InScopeAsync<ICommunityEventRepository>(async events =>
        {
            var communityEvent = await events.GetAsync(CommunityEventId.From(gathering.Id));

            decide(communityEvent!, DateTimeOffset.UtcNow);
        });

    private Task StaffAsync(Guid organizationId, Action<Organization, DateTimeOffset> decide) =>
        InScopeAsync<IOrganizationRepository>(async organizations =>
        {
            var organization = await organizations.GetAsync(OrganizationId.From(organizationId));

            decide(organization!, DateTimeOffset.UtcNow);
        });

    private async Task InScopeAsync<TRepository>(Func<TRepository, Task> act)
        where TRepository : notnull
    {
        using var scope = Factory.Services.CreateScope();

        await act(scope.ServiceProvider.GetRequiredService<TRepository>());
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>Whether somebody who does not know of the event finds it by its name.</summary>
    private static async Task<bool> IsFoundAsync(Scene scene, Gathering gathering)
    {
        var page = await SendAsync(scene.Stranger.GetAsync(
            $"{Root}/events?q={Uri.EscapeDataString(gathering.Title)}"));

        return page.GetProperty("items").EnumerateArray()
            .Any(row => row.GetProperty("eventId").GetGuid() == gathering.Id);
    }

    /// <summary>The event as it is suggested to somebody who does not know of it, or null.</summary>
    private async Task<RecommendationShape?> SuggestedAsync(Scene scene, Gathering gathering)
    {
        var page = await SuggestionsAsync(scene.Stranger, "events", scene.Country);

        page.Should().Contain(
            item => item.TargetId == scene.Beside.Id, "the page has to be one that events are on");

        return page.SingleOrDefault(item => item.TargetId == gathering.Id);
    }

    private async Task<IReadOnlyList<Guid>> SuggestedOrganizationsAsync(HttpClient person, string country) =>
        (await SuggestionsAsync(person, "organizations", country)).Select(item => item.TargetId).ToList();

    private async Task<IReadOnlyList<RecommendationShape>> SuggestionsAsync(
        HttpClient person, string kind, string country)
    {
        await Factory.DrainOutboxAsync();

        var page = await SendAsync(person.GetAsync(
            $"{Suggestions}/{kind}?country={country}&limit=100&refresh=true"));

        return page.Deserialize<RecommendationPageShape>(JsonOptions)!.Items;
    }

    /// <summary>What Recommendations holds of the event, shown to people or not, or null.</summary>
    private Task<RecommendationCandidate?> EntryAsync(Gathering gathering) =>
        Factory.ReadAsync(database => database.Set<RecommendationCandidate>()
            .AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.Target.TargetId == gathering.Id));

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
