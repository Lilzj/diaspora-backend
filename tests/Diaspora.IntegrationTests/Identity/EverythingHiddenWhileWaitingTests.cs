using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Location.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Community.Extensibility.Feeds;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Integration;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Location.Extensibility;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Integration;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// The promise as a whole: a member with one of everything asks for their account to be deleted, and from that
/// moment no route that reads gives any of it, or their name, to anybody else (23 Dec 2026).
/// <para>
/// <b>The routes come from the contract</b>, so one that is added later is asked too. Each module's own test says
/// where its things are and in which numbers. This one is for the place nobody thought of: everything they put up
/// has the same word in it, and no page may have that word.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed partial class EverythingHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Base = "/api/v1/";

    /// <summary>A hashtag keeps its number of uses whatever becomes of a post, so it is not the word itself.</summary>
    private const string Hashtag = "harbourbirds";

    private static readonly TestStreet Street = new(-4.6283, 55.4627);

    /// <summary>At least one route of every module, which has to find something before they ask.</summary>
    private static readonly string[] EveryModule =
    [
        "marketplace", "marketplace/listings/{listingId}", "marketplace/sellers/{sellerId}",
        "housing/search", "housing/listings/{idOrSlug}", "housing/landlords/{idOrSlug}",
        "jobs/{jobId}", "jobs/employers/{idOrSlug}",
        "providers", "providers/{providerId}",
        "creators/{creatorId}", "creators/by-user/{userId}",
        "community/feeds/{feedKey}", "community/posts/{postId}", "community/posts/{postId}/comments",
        "community-life/events", "community-life/events/{idOrSlug}", "community-life/events/series/{idOrSlug}",
        "community-life/organizations/{idOrSlug}",
        "communities", "communities/campaigns", "communities/memberships/discover",
        "guides", "guides/{guideId}", "knowledge/search",
        "financial/donations/causes",
        "location/nearby", "trust/profiles/{userId}",
        "recommendations/marketplace"
    ];

    /// <summary>The feeds that are about others. The two left out are the reader's own.</summary>
    private static readonly string[] Feeds =
    [
        FeedKeys.Home, FeedKeys.Following, FeedKeys.Nearby, FeedKeys.Trending, FeedKeys.Country,
        FeedKeys.Neighborhood, FeedKeys.Contributor, FeedKeys.Organization, FeedKeys.Hashtag
    ];

    /// <summary>
    /// A community that is archived keeps its own page, and the erasure archives one that nobody else belongs to.
    /// Nothing on it names a member. It is out of the directory and the search.
    /// </summary>
    private static readonly string[] StillThere =
    [
        "communities/{idOrSlug}"
    ];

    public EverythingHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Nobody_reads_anything_of_theirs_on_any_route_while_they_wait()
    {
        var member = await MemberAsync();
        var things = await OneOfEverythingAsync(member, host: await MemberAsync());
        await Factory.DrainOutboxAsync();

        var guest = Factory.CreateClient();
        var stranger = (await MemberAsync()).Client;

        var before = await FoundByAsync(Questions(things), things, guest, stranger);
        EveryModule.Except(before.Select(question => question.Route))
            .Should().BeEmpty("a route that finds nothing would find nothing hidden either");

        await AskToBeDeletedAsync(member);
        AddressesOf((await FoundByAsync(before, things, guest, stranger))
                .Where(question => !StillThere.Contains(question.Route)))
            .Should().BeEmpty("they were told their account is hidden straight away");

        await SignInAgainAsync(member);

        // Somebody new: suggestions are put together once in half an hour, and the stranger has those that were
        // made while the member waited.
        var newcomer = (await MemberAsync()).Client;
        AddressesOf(before.Except(await FoundByAsync(before, things, guest, newcomer)))
            .Should().BeEmpty("signing in takes the deletion back");
    }

    /// <summary>
    /// What modules ask each other about a thing, which no route has on it: how many there are in an area, and
    /// whether it is there to be commented on, saved or shared. Every module that answers is asked.
    /// </summary>
    [Fact]
    public async Task No_module_counts_or_knows_anything_of_theirs_for_another_while_they_wait()
    {
        Task<int> OrganizationsInTheCountryAsync() => AskAsync<IOrganizationStatistics, int>(
            repository => repository.CountInCountryAsync(Country));

        var member = await MemberAsync();
        var organizations = await OrganizationsInTheCountryAsync();
        var things = await OneOfEverythingAsync(member, host: await MemberAsync());
        var area = await FileUnderAnAreaAsync(things);

        var kinds = await AskAsync<IEnumerable<ICommunityContentSource>, List<CommunityContentType>>(
            sources => Task.FromResult(sources.Select(source => source.ContentType).ToList()));
        kinds.Except(things.ByKind.Keys).Should().BeEquivalentTo(
            [CommunityContentType.Poll, CommunityContentType.Message, CommunityContentType.Notice],
            "a poll is the community's, a message is also the other person's, and a notice is official");

        var counted = await AskAsync<IEnumerable<ILocationResourceCounter>, List<string>>(
            counters => Task.FromResult(counters.Select(counter => counter.ResourceType).ToList()));
        counted.Should().HaveCount(Filed.Length, "each of them counts one of these");

        var places = new Dictionary<string, Func<Task<int>>>
        {
            ["organizations in the area"] = () => AskAsync<IOrganizationStatistics, int>(
                repository => repository.CountInAreaAsync(area.Value)),
            ["organizations in the country"] = Above(organizations, OrganizationsInTheCountryAsync),
            ["the organization, for whoever lists some"] = () => AskAsync<IOrganizationDirectory, int>(
                async organizations => await organizations.FindAsync(
                    things.ByKind[CommunityContentType.Organization]) is { IsDiscoverable: true, IsPrivate: false } ? 1 : 0),
            ["the guide, for a page that names it"] = () => AskAsync<IGuideDirectory, int>(
                async guides => await guides.ExistsAsync(things.ByKind[CommunityContentType.Guide]) ? 1 : 0),
            ["the business, for a page that names it"] = () => AskAsync<IProviderDirectory, int>(
                async businesses =>
                    await businesses.FindAsync(things.ByKind[CommunityContentType.Listing]) is null ? 0 : 1)
        };

        foreach (var kind in counted)
        {
            places[$"{kind} in the area"] = () => AskAsync<IEnumerable<ILocationResourceCounter>, int>(
                counters => counters.Single(counter => counter.ResourceType == kind)
                    .CountInAreaAsync(AreaId.New(), area));
        }

        Func<Task<int>> ByItself(CommunityContentType kind, Guid thing) =>
            () => AskAsync<IEnumerable<ICommunityContentSource>, int>(
                async sources => Exists(await sources.Single(source => source.ContentType == kind)
                    .DescribeAsync(thing)));

        foreach (var (kind, thing) in things.ByKind.Where(one => one.Key != CommunityContentType.Member))
        {
            places[$"{kind} by itself"] = ByItself(kind, thing);
            places[$"{kind} among others"] = () => AskAsync<IEnumerable<ICommunityContentSource>, int>(
                async sources => Exists((await sources.Single(source => source.ContentType == kind)
                    .DescribeManyAsync([thing])).GetValueOrDefault(thing)));
        }

        await HiddenWhileWaitingAsync(member, places);

        await AskToBeDeletedAsync(member);
        (await ByItself(CommunityContentType.Member, member.Id)())
            .Should().Be(1, "asking to be deleted is no way out of being reported");

        static int Exists(ContentDescriptor? thing) => thing is { Exists: true } ? 1 : 0;
    }

    /// <summary>
    /// The day can pass with the account still there: the erasure waits its turn, and it is put off while money
    /// is not settled. Nothing comes back in between.
    /// </summary>
    [Fact]
    public async Task Nothing_comes_back_when_the_day_has_passed_and_the_account_is_still_there()
    {
        var member = await MemberAsync();
        var guest = Factory.CreateClient();

        var (_, item) = await ItemAsync(member, Words("lantern"), Street);
        var listing = Opens(guest, $"{Base}marketplace/listings/{item}");

        await AskToBeDeletedAsync(member);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddDays(-1));
        (await listing()).Should().Be(0, "it is overdue");

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddDays(7));
        (await listing()).Should().Be(0, "it was put off for a week");
    }

    /// <summary>One request: the route as the contract has it, the address that is asked, and by whom.</summary>
    private sealed record Question(string Route, string Address, bool AsGuest);

    /// <summary>All of them in one text: an assertion about a list names only its first.</summary>
    private static string AddressesOf(IEnumerable<Question> questions) =>
        string.Join(", ", questions.Select(question => question.Address));

    /// <summary>
    /// What the member has, by the route it stands in and by what other modules call it, and what a page that
    /// shows any of it says.
    /// </summary>
    private sealed record Things(
        string Word,
        Guid Member,
        IReadOnlyList<(string Route, string Value)> Values,
        IReadOnlyDictionary<CommunityContentType, Guid> ByKind,
        IReadOnlyList<string> Marks);

    /// <summary>What can stand in an area.</summary>
    private static readonly (Type Thing, CommunityContentType Kind)[] Filed =
    [
        (typeof(CommunityPost), CommunityContentType.Post),
        (typeof(CommunityEvent), CommunityContentType.Event),
        (typeof(Guide), CommunityContentType.Guide),
        (typeof(HousingListing), CommunityContentType.Housing),
        (typeof(JobPosting), CommunityContentType.Job),
        (typeof(MarketplaceListing), CommunityContentType.Marketplace),
        (typeof(Provider), CommunityContentType.Listing)
    ];

    private static async Task<List<Question>> FoundByAsync(
        IEnumerable<Question> questions, Things things, HttpClient guest, HttpClient stranger)
    {
        var found = new List<Question>();

        foreach (var question in questions)
        {
            var answer = await (question.AsGuest ? guest : stranger).GetAsync(Base + question.Address);

            if (!answer.IsSuccessStatusCode)
            {
                continue;
            }

            var page = await answer.Content.ReadAsStringAsync();

            if (things.Marks.Any(mark => page.Contains(mark, StringComparison.OrdinalIgnoreCase)))
            {
                found.Add(question);
            }
        }

        return found;
    }

    // ── The questions ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every route that reads, asked for their things, for the word in them, for the place they are at and for the
    /// country, as far as it takes that; and as a guest where the contract lets a guest in.
    /// </summary>
    private static List<Question> Questions(Things things)
    {
        using var contract = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(RepositoryRoot.Current.FullName, "contracts", "Diaspora.Api.json")));

        var questions = new List<Question>();

        foreach (var path in contract.RootElement.GetProperty("paths").EnumerateObject())
        {
            // Outside of it are the root and the two pages a payment returns to. Under "privacy" is what the
            // platform has about the reader, which takes seconds to gather.
            if (!path.Name.StartsWith(Base, StringComparison.Ordinal)
                || path.Name.StartsWith($"{Base}privacy/", StringComparison.Ordinal)
                || !path.Value.TryGetProperty("get", out var read))
            {
                continue;
            }

            var route = path.Name[Base.Length..];
            var open = read.TryGetProperty("security", out var security) && security.GetArrayLength() == 0;
            var takes = read.TryGetProperty("parameters", out var parameters)
                ? parameters.EnumerateArray()
                    .Where(parameter => parameter.GetProperty("in").GetString() == "query")
                    .Select(parameter => parameter.GetProperty("name").GetString()!)
                    .ToList()
                : [];

            questions.AddRange(
                from query in Queries(route, takes, things).Distinct()
                from address in Addresses(route, things)
                from asGuest in open ? (bool[])[true, false] : [false]
                select new Question(route, address + query, asGuest));
        }

        return questions;
    }

    private static IEnumerable<string> Queries(string route, List<string> takes, Things things)
    {
        // Not the whole word: a page that repeats what was asked would seem to have found it.
        var word = things.Word[..^3];
        var here = string.Create(
            CultureInfo.InvariantCulture,
            $"{Street.Latitude + 0.01},{Street.Latitude - 0.01},{Street.Longitude + 0.01},{Street.Longitude - 0.01}");
        var edges = here.Split(',');

        (string, string)[] many =
            [("limit", "50"), ("take", "50"), ("pageSize", "50"), ("from", Day(-1)), ("to", Day(20))];
        (string, string)[] inTheCountry = [("country", Country), ("countryCode", Country)];

        yield return Query([.. many, .. inTheCountry]);
        yield return Query(
        [
            .. many, .. inTheCountry,
            ("q", word), ("query", word), ("search", word), ("term", word), ("text", word)
        ]);
        yield return Query(
        [
            .. many,
            ("latitude", edges[0]), ("longitude", edges[2]), ("radiusKm", "5"), ("bounds", here), ("zoom", "15"),
            ("north", edges[0]), ("south", edges[1]), ("east", edges[2]), ("west", edges[3])
        ]);

        // The feed of one person or one hashtag, and what is popular among the things of one kind.
        yield return Query([("subjectId", things.Member.ToString()), ("hashtag", Hashtag)]);

        foreach (var kind in route == "recommendations/trending"
            ? (string[])["Job", "MarketplaceListing", "HousingListing", "Provider", "Guide", "Organization", "Event"]
            : [])
        {
            yield return Query([.. inTheCountry, ("type", kind)]);
        }

        string Query((string Name, string Value)[] values)
        {
            var asked = values
                .Where(value => takes.Contains(value.Name, StringComparer.OrdinalIgnoreCase))
                .Select(value => $"{value.Name}={Uri.EscapeDataString(value.Value)}")
                .ToList();

            return asked.Count == 0 ? string.Empty : "?" + string.Join('&', asked);
        }
    }

    private static string Day(int from) =>
        DateTimeOffset.UtcNow.AddDays(from).ToString("yyyy-MM-ddT00:00:00Z", CultureInfo.InvariantCulture);

    /// <summary>
    /// A route with their things in it. One that takes something they do not have, such as a wallet, is asked for
    /// what does not exist.
    /// </summary>
    private static IEnumerable<string> Addresses(string route, Things things)
    {
        IEnumerable<string> addresses = [route];

        foreach (var name in Parameter().Matches(route).Select(match => match.Value))
        {
            var values = things.Values
                .Where(value => route.StartsWith(value.Route, StringComparison.Ordinal)
                    && value.Route.EndsWith(name, StringComparison.Ordinal))
                .Select(value => value.Value)
                .DefaultIfEmpty(name is "{countryCode}" or "{code}" ? Country : Guid.NewGuid().ToString())
                .ToList();

            addresses = addresses
                .SelectMany(address => values.Select(value => address.Replace(name, value, StringComparison.Ordinal)))
                .ToList();
        }

        return addresses;
    }

    [GeneratedRegex(@"\{[^}]+\}")]
    private static partial Regex Parameter();

    // ── The things ───────────────────────────────────────────────────────────────────────────

    private async Task<Things> OneOfEverythingAsync(WaitingTestMember member, WaitingTestMember host)
    {
        var word = Words("kestrel");
        var name = Words("Zenobia ");
        await RenameAsync(member, name);
        await MayRaiseAndGiveAsync(member);

        var (shop, item) = await ItemAsync(member, word, Street);
        var landlord = await LandlordAsync(member, $"{word} Homes");
        var home = await HomeAsync(member, word, Street);
        await PostAsync(member, $"{Base}housing/listings/{home}/publish");
        var (employer, job) = await JobAsync(member, word, Street);
        var business = await BusinessAsync(member, word, Street);
        var creator = await CreatorAsync(member, $"I am a {word}.");
        var post = await UpdateAsync(member, $"A {word} over the harbour. #{Hashtag}", Street);
        var gathering = await EventAsync(member, word, Street);
        var series = await SeriesAsync(member, $"{word} evenings");
        var organization = await OrganizationAsync(member, $"{word} society", Street);
        var community = await CommunityAsync(member, $"{word} islanders");
        var guide = await GuideAsync(member, $"Watching the {word}");
        var fundraiser = await FundraiserAsync(member, $"{word}.jpg");

        await DataAsync(await member.Client.PutAsJsonAsync($"{Base}communities/{organization}/membership", new
        {
            summary = "Join us.",
            visibility = "Public",
            isOpen = true,
            requiresApproval = false,
            tiers = new[] { new { name = "Friend", description = "Free.", billingPeriod = "Yearly", sortOrder = 0 } }
        }, JsonOptions));
        await PostAsync(member, $"{Base}location/me/countries", new
        {
            countryCode = Country,
            arrivedOn = new DateOnly(2014, 3, 1),
            role = "Worker"
        });

        // What is theirs among somebody else's: a comment, a name on the bill.
        var update = await UpdateAsync(host, "What bird is this?", Street);
        var comment = (await PostAsync(
                member, $"{Base}community/posts/{update}/comments", new { body = $"It is a {word}." }))
            .GetProperty("commentId").GetGuid();
        var lecture = await EventAsync(host, "Birds of the bay", Street);
        await DataAsync(await host.Client.PutAsJsonAsync($"{Base}community-life/events/{lecture}/speakers", new
        {
            speakers = new[] { new { name, memberUserId = member.Id } }
        }, JsonOptions));

        await OpenThePageOfTheCountryAsync(guide);

        var dates = (await GetAsync(host.Client, $"{Base}community-life/events/series/{series}/occurrences"))
            .GetProperty("items").EnumerateArray()
            .Select(date => date.GetProperty("occurrenceId").GetGuid()).Take(1);

        (string, string)[] values =
        [
            ("marketplace/listings/{listingId}", item.ToString()),
            ("marketplace/listings/by-slug/{slug}", await SlugOfAsync($"marketplace/listings/{item}")),
            ("marketplace/sellers/{sellerId}", shop.ToString()),
            ("marketplace/sellers/by-slug/{slug}", await SlugOfAsync($"marketplace/sellers/{shop}")),
            ("marketplace/categories/{key}", "bicycles"),
            ("housing/listings/{idOrSlug}", home.ToString()),
            ("housing/listings/{listingId}", home.ToString()),
            ("housing/landlords/{idOrSlug}", landlord.ToString()),
            ("housing/landlords/{landlordId}", landlord.ToString()),
            ("jobs/employers/{idOrSlug}", employer.ToString()),
            ("jobs/slug/{slug}", await SlugOfAsync($"jobs/{job}")),
            ("jobs/{jobId}", job.ToString()),
            ("providers/slug/{slug}", await SlugOfAsync($"providers/{business}")),
            ("providers/{providerId}", business.ToString()),
            ("creators/by-user/{userId}", member.Id.ToString()),
            ("creators/{creatorId}", creator.ToString()),
            ("community/posts/{postId}", post.ToString()),
            ("community/posts/{postId}", update.ToString()),
            ("community/content/{contentType}", "post"),
            ("community/content/{contentType}/{contentId}", post.ToString()),
            ("community/content/{contentType}/{contentId}", update.ToString()),
            .. Feeds.Select(feed => ("community/feeds/{feedKey}", feed)),
            ("community-life/events/series/{idOrSlug}", series.ToString()),
            ("community-life/events/series/{seriesId}", series.ToString()),
            .. dates.Select(date => ("community-life/events/occurrences/{occurrenceId}", date.ToString())),
            ("community-life/events/{idOrSlug}", gathering.ToString()),
            ("community-life/events/{idOrSlug}", lecture.ToString()),
            ("community-life/events/{eventId}", gathering.ToString()),
            ("community-life/organizations/{idOrSlug}", organization.ToString()),
            ("community-life/organizations/{organizationId}", organization.ToString()),
            ("communities/organizations/{organizationId}", organization.ToString()),
            ("communities/{organizationId}", organization.ToString()),
            ("communities/campaigns/{campaignId}", fundraiser.ToString()),
            ("communities/{idOrSlug}", community),
            ("guides/slug/{slug}", await SlugOfAsync($"guides/{guide}")),
            ("guides/authors/{authorId}", member.Id.ToString()),
            ("guides/categories/{categoryKey}", "getting-started"),
            ("guides/{guideId}", guide.ToString()),
            ("guides/{guideId}/versions/{versionNumber}", "1"),
            ("knowledge/countries/{countryCode}/categories/{categoryKey}", "getting-started"),
            ("knowledge/guides/{guideId}", guide.ToString()),
            ("financial/campaigns/{campaignId}", fundraiser.ToString()),
            ("location/users/{userId}", member.Id.ToString()),
            ("trust/profiles/{userId}", member.Id.ToString()),
            .. Enum.GetNames<RecommendationSurface>()
                .Select(surface => ("recommendations/surface/{surface}", surface))
        ];

        var byKind = new Dictionary<CommunityContentType, Guid>
        {
            [CommunityContentType.Post] = post,
            [CommunityContentType.Comment] = comment,
            [CommunityContentType.Guide] = guide,
            [CommunityContentType.Listing] = business,
            [CommunityContentType.Job] = job,
            [CommunityContentType.Housing] = home,
            [CommunityContentType.Marketplace] = item,
            [CommunityContentType.Event] = gathering,
            [CommunityContentType.Organization] = organization,
            [CommunityContentType.Member] = member.Id
        };

        // A trust profile has no words of theirs. It says whose it is.
        return new Things(word, member.Id, values, byKind, [word, name, $"\"userId\":\"{member.Id}\""]);

        Task<string> SlugOfAsync(string thing) => SlugAsync(host.Client, Base + thing);
    }

    /// <summary>
    /// Files their things under an area of their own. What is put up today is found by its point; what was filed
    /// under an area before that still is, and an area counts it.
    /// </summary>
    private async Task<HierarchyPath> FileUnderAnAreaAsync(Things things)
    {
        var area = HierarchyPath.TryCreate($"/{Country}/{Words("bay-")}").Value;

        await Factory.ReadAsync(async db =>
        {
            foreach (var (type, kind) in Filed.Append((typeof(Organization), CommunityContentType.Organization)))
            {
                var key = db.Model.FindEntityType(type)!.FindPrimaryKey()!.Properties.Single().ClrType;
                var thing = await db.FindAsync(type, Activator.CreateInstance(key, things.ByKind[kind]));
                var place = db.Entry(thing!).Reference("Location").TargetEntry!;

                // Two modules call it by the other name.
                var column = place.Metadata.FindProperty("AreaPath") is null ? "HierarchyPath" : "AreaPath";
                place.Property(column).CurrentValue = area.Value;
            }

            return await db.SaveChangesAsync();
        });

        return area;
    }

    /// <summary>A name nobody else has: every other member of a test is called the same.</summary>
    private static async Task RenameAsync(WaitingTestMember member, string name) =>
        await DataAsync(await member.Client.PutAsJsonAsync($"{Base}auth/profile", new
        {
            fullName = name,
            nationality = "NG",
            countryOfResidence = "CA",
            preferredLanguage = "en",
            preferredTimeZone = "UTC"
        }, JsonOptions));
}
