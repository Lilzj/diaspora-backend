using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Application.Services;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a saved search finds, what it says when that is gone, and what is left of it afterwards (25 Dec 2026).
/// <para>
/// The app saves a search for businesses as <c>q</c> and <c>categoryId</c>, and no business had either, so none was
/// ever found. "No longer available" was not said about anything a search had found before, and was called a new
/// match when it was.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class SavedSearchFindingsTests : PooledIdentityTestBase
{
    private const string Module = "AutomationDefinition";
    private const string Matches = "saved search matches";
    private const string Searches = "/api/v1/automations/saved-searches";
    private const string Businesses = "/api/v1/providers";

    private const string Homes = "housing";
    private const string Items = "marketplace";
    private const string NewMatch = "newMatch";
    private const string Gone = "availabilityChange";
    private const string Name = "My search";

    private readonly string _word = $"zq{Guid.NewGuid():N}"[..14];

    public SavedSearchFindingsTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Businesses ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A saved search promises more of what the member saw when they saved it, so each one here is asked of the
    /// business search as well, and the two have to agree.
    /// </summary>
    [Fact]
    public async Task A_saved_search_finds_the_businesses_that_the_search_itself_lists()
    {
        var seeker = await PersonAsync();
        var categories = (await seeker.GetAsync($"{Businesses}/categories")).EnumerateArray()
            .ToDictionary(row => row.GetProperty("slug").GetString()!, row => row.GetProperty("categoryId").GetString());

        var restaurants = categories["restaurants"];
        var food = categories["food-restaurants"];
        var takeaway = categories["takeaway"];

        var searches = new Dictionary<string, (string? Q, string? CategoryId, bool Finds)>
        {
            ["a word of the name"] = (_word, null, true),
            ["part of a word of the name"] = (_word[4..10].ToUpperInvariant(), null, true),
            ["a word that has a capital there"] = ("kitchen", null, true),
            ["a word of the description"] = ($"d{_word}", null, true),
            ["a tag"] = ($"t{_word}", null, true),
            ["a sentence with one word of it"] = ($"where can I find {_word} or something else", null, true),
            ["a word for its category"] = ("eatery", null, true),
            ["a word for the category above"] = ("food", null, true),
            ["its category"] = (null, restaurants, true),
            ["the category above"] = (null, food, true),
            ["its category and a word of the name"] = (_word, restaurants, true),
            ["words that say nothing"] = ("services near me", restaurants, true),
            ["another word"] = ($"x{_word}", null, false),
            ["part of a word for its category"] = ("atery", null, false),
            ["another category"] = (null, takeaway, false),
            ["another category and a word of the name"] = (_word, takeaway, false),
            ["its category and another word"] = ($"x{_word}", restaurants, false)
        };

        foreach (var (name, search) in searches)
        {
            await SaveAsync(seeker, "providers", name, Criteria(search.Q, search.CategoryId), [NewMatch]);
        }

        var business = await BusinessAsync(await PersonAsync());
        await Factory.DrainOutboxAsync();

        var expected = searches.ToDictionary(search => search.Key, search => search.Value.Finds);

        var listed = new Dictionary<string, bool>();

        foreach (var (name, search) in searches)
        {
            listed[name] = (await seeker.GetAsync(
                    $"{Businesses}?query={Uri.EscapeDataString(search.Q ?? "")}&category={search.CategoryId}&sort=Newest&limit=50"))
                .GetProperty("items").EnumerateArray()
                .Any(row => row.GetProperty("providerId").GetGuid() == business);
        }

        listed.Should().BeEquivalentTo(expected, "this is what the business search does");
        (await CountsAsync(seeker)).ToDictionary(search => search.Key, search => search.Value > 0)
            .Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task A_business_that_fits_is_told_of_once()
    {
        var seeker = await PersonAsync();
        var category = (await seeker.GetAsync($"{Businesses}/categories")).EnumerateArray()
            .Single(row => row.GetProperty("slug").GetString() == "restaurants").GetProperty("categoryId").GetString();
        await SaveAsync(seeker, "providers", Name, Criteria(_word, category), [NewMatch]);

        var owner = await PersonAsync();
        var business = await BusinessAsync(owner);

        var told = new Message($"New match for {Name}", $"Kitchen {_word}");
        (await ToldAsync(seeker)).Should().Equal(told);

        await StatusAsync(owner, business, "Paused");
        await StatusAsync(owner, business, "Active");

        (await ToldAsync(seeker)).Should().Equal(told);
    }

    /// <summary>One that was on its way when this came out says what the business is called and what it is.</summary>
    [Fact]
    public async Task A_message_from_before_is_found_by_what_it_says()
    {
        var seeker = await PersonAsync();
        var category = Guid.NewGuid();
        await SaveAsync(seeker, "providers", "Name", Criteria(_word, null), [NewMatch]);
        await SaveAsync(seeker, "providers", "Category", Criteria(null, category.ToString()), [NewMatch]);
        await SaveAsync(seeker, "providers", "Description", Criteria($"d{_word}", null), [NewMatch]);

        await Factory.PublishFactsAsync(new ProviderPublishedIntegrationEvent
        {
            ProviderId = Guid.NewGuid(),
            OwnerId = Guid.NewGuid(),
            ProviderType = "Business",
            CategoryId = category,
            Name = $"Kitchen {_word}",
            Visibility = "Public",
            PublishedAt = DateTimeOffset.UtcNow
        });
        await Factory.DrainOutboxAsync();

        (await CountsAsync(seeker)).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["Name"] = 1, ["Category"] = 1, ["Description"] = 0 });
    }

    // ── "No longer available" ───────────────────────────────────────────────────────────────

    /// <summary>A price is no part of what is said about something sold, and the search found it by its price.</summary>
    [Theory]
    [InlineData(Homes, "instant")]
    [InlineData(Homes, "daily")]
    [InlineData(Items, "instant")]
    [InlineData(Items, "daily")]
    public async Task What_a_search_found_and_has_gone_is_said_once(string subject, string frequency)
    {
        var seeker = await PersonAsync();
        await SaveAsync(
            seeker, subject, Name, new { country = "MU", maxPrice = "20000" }, [NewMatch, Gone], frequency);

        var title = $"The one {_word}";
        var (owner, page) = await PutUpAsync(subject, title);
        await GoAsync(owner, page);

        Message[] both = [IsNew(title), IsGone(title)];
        (await ToldAsync(seeker)).Should().Equal(both);
        (await CountsAsync(seeker))[Name].Should().Be(1, "something that is gone is not another match");

        // Sold is for good, but a home comes back on offer when its tenant leaves.
        if (subject == Homes)
        {
            await DataAsync(await owner.PostAsync($"{page}/publish", new { }));
            await GoAsync(owner, page);

            (await ToldAsync(seeker)).Should().Equal(both);
        }
    }

    [Theory]
    [InlineData(NewMatch)]
    [InlineData(Gone)]
    public async Task A_search_says_only_what_it_was_asked_to(string watched)
    {
        var seeker = await PersonAsync();
        await SaveAsync(seeker, Homes, Name, new { country = "MU", maxPrice = "20000" }, [watched]);

        var title = $"The one {_word}";
        var (owner, page) = await PutUpAsync(Homes, title);
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Should().Equal(watched == NewMatch ? IsNew(title) : IsGone(title));
    }

    [Theory]
    [InlineData("country", "SM")]
    [InlineData("maxPrice", "10")]
    public async Task What_a_search_never_found_goes_unsaid(string key, string value)
    {
        var seeker = await PersonAsync();
        await SaveAsync(seeker, Homes, Name, new Dictionary<string, string> { [key] = value }, [NewMatch, Gone]);

        var (owner, page) = await PutUpAsync(Homes, $"The one {_word}");
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Should().BeEmpty();
    }

    /// <summary>They saw it when they saved the search. It is not new to them when it comes back.</summary>
    [Fact]
    public async Task What_was_there_when_the_search_was_saved_is_said_to_be_gone_once()
    {
        var title = $"The one {_word}";
        var (owner, page) = await PutUpAsync(Homes, title);

        var seeker = await PersonAsync();
        await SaveAsync(seeker, Homes, Name, new { country = "MU" }, [NewMatch, Gone]);
        await SaveAsync(seeker, Homes, "In San Marino", new { country = "SM" }, [NewMatch, Gone]);

        await GoAsync(owner, page);
        (await ToldAsync(seeker)).Should().Equal(IsGone(title));
        (await CountsAsync(seeker)).Values.Should().Equal(0, 0);

        await DataAsync(await owner.PostAsync($"{page}/publish", new { }));
        await GoAsync(owner, page);
        (await ToldAsync(seeker)).Should().Equal(IsGone(title));
    }

    /// <summary>The item is the news, however many of theirs were watching it.</summary>
    [Theory]
    [InlineData("instant", "notify.self")]
    [InlineData("daily", "notify.self")]
    [InlineData("daily", "notify.push")]
    public async Task One_thing_that_is_gone_is_one_message(string frequency, string action)
    {
        var seeker = await PersonAsync();
        await SaveAsync(seeker, Homes, Name, new { country = "MU" }, [NewMatch, Gone], frequency);
        await SaveAsync(seeker, Homes, "Another", new { country = "MU", maxPrice = "20000" }, [NewMatch, Gone], frequency);
        await DataAsync(await seeker.PostAsync("/api/v1/automations", new
        {
            name = "Gone",
            trigger = new { key = "savedSearch.availabilityChanged", parameters = "{}" },
            actions = new[] { new { key = action, parameters = "{}" } },
            status = "ACTIVE",
            idempotencyKey = Guid.NewGuid().ToString("N")
        }));

        var (owner, page) = await PutUpAsync(Homes, $"The one {_word}");
        (await ToldAsync(seeker)).Should().ContainSingle();

        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Should().HaveCount(2);
    }

    /// <summary>
    /// Two deliveries of one fact at the same moment both read that nothing was said yet. The second to save is
    /// refused, and finds nothing left to say when it is tried again.
    /// </summary>
    [Fact]
    public async Task Only_one_of_two_can_say_that_it_is_gone()
    {
        var seeker = await PersonAsync();
        await SaveAsync(seeker, Homes, Name, new { country = "MU" }, [NewMatch, Gone]);
        var (_, page) = await PutUpAsync(Homes, $"The one {_word}");
        await Factory.DrainOutboxAsync();
        var home = Guid.Parse(page.Split('/')[^1]);

        using var first = Factory.Services.CreateScope();
        using var second = Factory.Services.CreateScope();
        var one = await RecordGoneAsync(first, home);
        var other = await RecordGoneAsync(second, home);

        await one.SaveChangesAsync();
        await other.Invoking(db => db.SaveChangesAsync()).Should().ThrowAsync<ConcurrencyConflictException>();
    }

    private static async Task<DiasporaDbContext> RecordGoneAsync(IServiceScope scope, Guid item)
    {
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        (await db.Set<SavedSearchMatch>().AsTracking().FirstAsync(row => row.MatchedItemId == item)).RecordGone();

        return db;
    }

    // ── What is left ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_search_that_is_deleted_takes_what_it_found_with_it()
    {
        var seeker = await PersonAsync();
        var other = await PersonAsync();
        var search = await SaveAsync(seeker, Homes, Name, new { country = "MU" }, [NewMatch]);
        await SaveAsync(other, Homes, Name, new { country = "MU" }, [NewMatch]);

        var (_, page) = await PutUpAsync(Homes, $"The one {_word}");
        await Factory.DrainOutboxAsync();
        var home = Guid.Parse(page.Split('/')[^1]);
        (await FoundAsync(home)).Should().Contain(search).And.HaveCountGreaterThan(1);
        var before = await FoundAsync(home);

        await DataAsync(await other.Client.DeleteAsync($"{Searches}/{search}"));
        (await FoundAsync(home)).Should().BeEquivalentTo(before, "it is not theirs to delete");

        await DataAsync(await seeker.Client.DeleteAsync($"{Searches}/{search}"));
        (await FoundAsync(home)).Should().BeEquivalentTo(before.Where(finder => finder != search));
    }

    /// <summary>Whatever is found or gone while somebody deletes the search is not kept for it either.</summary>
    [Theory]
    [InlineData(NewMatch)]
    [InlineData(Gone)]
    public async Task A_search_that_is_deleted_in_the_meantime_keeps_nothing(string change)
    {
        var seeker = await PersonAsync();
        var search = await SaveAsync(seeker, Homes, Name, new { country = "MU" }, [NewMatch, Gone]);
        var home = new SavedSearchCandidate(
            Guid.NewGuid(), $"The one {_word}", new Dictionary<string, string?> { ["country"] = "MU" }, null);
        var nobody = new HashSet<Guid>();

        using var scope = Factory.Services.CreateScope();
        var matcher = scope.ServiceProvider.GetRequiredService<SavedSearchMatcher>();
        var found = await matcher.FindAsync(SavedSearchSubject.Housing, home);
        var gone = await matcher.ListGoneAsync(SavedSearchSubject.Housing, home);

        await DataAsync(await seeker.Client.DeleteAsync($"{Searches}/{search}"));

        var record = () => change == NewMatch
            ? matcher.RecordAsync(SavedSearchSubject.Housing, home, found, nobody)
            : matcher.RecordGoneAsync(SavedSearchSubject.Housing, home, gone, nobody);

        await record.Should().ThrowAsync<ConcurrencyConflictException>();
        (await FoundAsync(home.ItemId)).Should().BeEmpty();
    }

    [Fact]
    public async Task An_account_that_is_erased_leaves_nothing_its_searches_found()
    {
        var seeker = await PersonAsync();
        var deleted = await SaveAsync(seeker, Homes, "Deleted", new { country = "MU" }, [NewMatch]);
        var kept = await SaveAsync(seeker, Homes, "Kept", new { country = "MU", maxPrice = "20000" }, [NewMatch, Gone]);

        var (owner, page) = await PutUpAsync(Homes, $"The one {_word}");
        await GoAsync(owner, page);
        await Factory.DrainOutboxAsync();
        var home = Guid.Parse(page.Split('/')[^1]);
        (await FoundAsync(home)).Should().Contain([deleted, kept]);

        await DataAsync(await seeker.Client.DeleteAsync($"{Searches}/{deleted}"));

        (await Factory.EraseModuleAsync(Module, seeker.Id)).Outcome(Matches).Count.Should().Be(1);
        (await FoundAsync(home)).Should().NotContain([deleted, kept]);
    }

    // ── People, and what they do ────────────────────────────────────────────────────────────

    private sealed record Message(string Title, string Body);

    private static Message IsNew(string title) => new($"New match for {Name}", title);

    private static Message IsGone(string title) =>
        new($"No longer available: {title}", $"It was in your saved search {Name}.");

    /// <summary>Somebody new. Whatever other tests left to be delivered is gone before they ask for anything.</summary>
    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        await Factory.DrainOutboxAsync();

        return Factory.Person(auth);
    }

    /// <summary>As the app writes them: what was not asked for is left out.</summary>
    private static Dictionary<string, string> Criteria(string? q, string? categoryId)
    {
        var criteria = new Dictionary<string, string>();

        if (q is not null)
        {
            criteria["q"] = q;
        }

        if (categoryId is not null)
        {
            criteria["categoryId"] = categoryId;
        }

        return criteria;
    }

    private static async Task<Guid> SaveAsync(
        ListingPerson person,
        string subject,
        string name,
        object criteria,
        string[] watchFor,
        string frequency = "instant") =>
        Guid.Parse((await DataAsync(await person.PostAsync(Searches, new
        {
            subject,
            name,
            criteria = JsonSerializer.Serialize(criteria, JsonOptions),
            querySummary = name,
            alertsEnabled = true,
            alertFrequency = frequency,
            watchFor
        }))).GetProperty("id").GetString()!);

    private static async Task<Dictionary<string, int>> CountsAsync(ListingPerson person) =>
        (await person.GetAsync(Searches)).EnumerateArray().ToDictionary(
            search => search.GetProperty("name").GetString()!,
            search => search.GetProperty("newMatchCount").GetInt32());

    /// <summary>What their searches and automations have told them, oldest first.</summary>
    private async Task<List<Message>> ToldAsync(ListingPerson person)
    {
        await Factory.DrainOutboxAsync();

        return
        [
            .. (await Factory.NoticesAsync(person.Id))
                .Where(notice => notice.TemplateKey.StartsWith("automation.", StringComparison.Ordinal))
                .Select(notice => new Message(notice.Title, notice.Body))
        ];
    }

    /// <summary>Whose rows there are about one item, by the search or automation that has them.</summary>
    private Task<List<Guid>> FoundAsync(Guid item) =>
        Factory.ReadAsync(async db => (await db.Set<SavedSearchMatch>().AsNoTracking()
                .Where(row => row.MatchedItemId == item)
                .ToListAsync())
            .Select(row => row.SavedSearchId.Value)
            .ToList());

    private async Task<Guid> BusinessAsync(ListingPerson owner)
    {
        var business = (await DataAsync(await owner.PostAsync(Businesses, new
        {
            name = $"Kitchen {_word}",
            providerType = "Business",
            category = "Restaurants",
            description = $"Home cooking, d{_word}, from Accra.",
            tags = new[] { $"t{_word}" },
            cityName = "London",
            countryCode = "GB",
            phone = "+442079460123"
        }))).GetProperty("providerId").GetGuid();

        await StatusAsync(owner, business, "Active");

        return business;
    }

    private static async Task StatusAsync(ListingPerson owner, Guid business, string status) =>
        await DataAsync(await owner.Client.PutAsJsonAsync($"{Businesses}/{business}/status", new { status }, JsonOptions));

    /// <summary>A home or something for sale, with its owner and the address its owner's requests go to.</summary>
    private async Task<(ListingPerson Owner, string Page)> PutUpAsync(string subject, string title)
    {
        var owner = await PersonAsync();

        if (subject == Homes)
        {
            await owner.LandlordAsync("Rose Hill Homes");

            return (owner, $"{Housing}/listings/{await owner.HomeAsync(title)}");
        }

        await owner.SellerAsync("Rose Hill Cycles");

        return (owner, $"{Marketplace}/listings/{await owner.ItemAsync(title)}");
    }

    /// <summary>Its owner says that it is let, or sold, after everybody has heard that it was there.</summary>
    private async Task GoAsync(ListingPerson owner, string page)
    {
        await Factory.DrainOutboxAsync();
        await DataAsync(await owner.PostAsync(
            $"{page}/{(page.StartsWith(Housing, StringComparison.Ordinal) ? "occupied" : "sold")}", new { }));
    }
}
