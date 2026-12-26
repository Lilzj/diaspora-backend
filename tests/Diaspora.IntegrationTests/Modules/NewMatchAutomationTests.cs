using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.SavedSearches;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A member who asks to be told when a home or a job comes up is told (24 Dec 2026).
/// <para>
/// The app offers both ready-made: "Tell me when a home matching what I need comes up" and "Tell me when a job I
/// would want is posted". Nothing ever set them off. The areas they ask for were compared with an identifier that no
/// home carries, and a saved search for homes in one place found nothing either.
/// </para>
/// <para>
/// The automations here are what the app sends when somebody saves one of the two. Each test has a town and a kind of
/// its own, because the collection's database is shared.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class NewMatchAutomationTests : PooledIdentityTestBase
{
    private const string Automations = "/api/v1/automations";
    private const string Homes = "housing";
    private const string Jobs = "jobs";
    private const string Items = "marketplace";

    private const string NewMatch = "savedSearch.newMatch";
    private const string NoLongerAvailable = "savedSearch.availabilityChanged";

    private const string AlertName = "Something for me";
    private const string GoneName = "Gone";
    private const string SearchName = "My search";

    private readonly string _town = $"Town {Guid.NewGuid():N}"[..20];
    private readonly string _kind = $"kind-{Guid.NewGuid():N}";
    private readonly Guid _theOne = Guid.NewGuid();

    public NewMatchAutomationTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── What fits ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_home_that_fits_reaches_whoever_asked_for_one()
    {
        var seeker = await PersonAsync();
        var alert = await AlertAsync(
            seeker, Homes, new Check("neighbourhood", "includes", "Curepipe, Quatre Bornes"),
            new Check("priceBelow", "lessThan", "20000"));

        var landlord = await PersonAsync();
        await landlord.LandlordAsync("Rose Hill Homes");
        var title = $"Two rooms {Guid.NewGuid():N}";
        await landlord.HomeAsync(title);

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, title));

        var run = (await RunsAsync(seeker, alert)).Should().ContainSingle().Subject;
        run.GetProperty("triggerSummary").GetString().Should().Be(title);
        run.GetProperty("conditionOutcomes").EnumerateArray()
            .Should().HaveCount(2).And.OnlyContain(outcome => outcome.GetProperty("matched").GetBoolean());
    }

    [Fact]
    public async Task A_job_that_fits_reaches_whoever_asked_for_one()
    {
        var seeker = await PersonAsync();
        await AlertAsync(
            seeker, Jobs, new Check("country", "equals", "SM"), new Check("category", "includes", "hospitality,cleaning"));

        var title = $"Night porter {Guid.NewGuid():N}";
        await PostJobAsync(await PersonAsync(), title);

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, title));
    }

    /// <summary>"Leave this empty to hear about every kind of job."</summary>
    [Fact]
    public async Task An_alert_that_names_no_kind_of_work_hears_of_every_kind()
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, Jobs, new Check("country", "equals", "SM"));

        await PublishAsync(Job("Cleaner", "cleaning"));
        await PublishAsync(Job("Night porter", "hospitality"));

        (await ToldAsync(seeker)).Should().Equal(
            new Message(AlertName, "Cleaner"), new Message(AlertName, "Night porter"));
    }

    /// <summary>
    /// The app asks "Which areas?" and people answer with names. A home has a town and often no more, so any of the
    /// names it has will do, written as people write them.
    /// </summary>
    [Theory]
    [InlineData("Flic en Flac")]
    [InlineData("flic-en-flac")]
    [InlineData("Curepipe, Flic en Flac")]
    [InlineData("La Résidence")]
    [InlineData("la residence")]
    [InlineData("Black River")]
    [InlineData("3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    public async Task A_home_is_found_by_any_name_its_place_has(string area)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, Homes, new Check("neighbourhood", "includes", area), new Check("category", "equals", _kind));

        await PublishAsync(Home("Two rooms") with
        {
            CityName = "Flic en Flac",
            NeighborhoodName = "La Résidence",
            RegionName = "Black River",
            NeighborhoodAreaId = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301")
        });

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "Two rooms"));
    }

    // ── What does not fit, and what nobody can find ─────────────────────────────────────────

    /// <summary>
    /// Nothing is sent, and nothing is written in the automation's history either: an entry for each home that did
    /// not fit would bury the ones that did.
    /// </summary>
    [Theory]
    [InlineData(Homes, "another town")]
    [InlineData(Homes, "dearer")]
    [InlineData(Homes, "no rent given")]
    [InlineData(Jobs, "another country")]
    [InlineData(Jobs, "another kind of work")]
    [InlineData(Jobs, "a home")]
    public async Task What_does_not_fit_is_not_sent(string subject, string difference)
    {
        var seeker = await PersonAsync();
        var alert = subject == Homes
            ? await AlertAsync(
                seeker, Homes, new Check("neighbourhood", "includes", _town), new Check("priceBelow", "lessThan", "20000"))
            : await AlertAsync(
                seeker, Jobs, new Check("country", "equals", "MU"), new Check("category", "includes", _kind));

        IIntegrationEvent other = difference switch
        {
            "another town" => Home("Not this one") with { CityName = $"{_town} North" },
            "dearer" => Home("Not this one") with { RentAmount = 20_001m },
            "no rent given" => Home("Not this one") with { IsRentDisclosed = false, RentAmount = null },
            "another country" => Job("Not this one", _kind) with { CountryCode = "SM" },
            "another kind of work" => Job("Not this one", $"{_kind}-other") with { CountryCode = "MU" },
            "a home" => Home("Not this one"),
            _ => throw new ArgumentOutOfRangeException(nameof(difference), difference, "Not a difference.")
        };

        await PublishAsync(other);

        (await ToldAsync(seeker)).Should().BeEmpty();
        (await RunsAsync(seeker, alert)).Should().BeEmpty();

        IIntegrationEvent one = subject == Homes ? Home("This one") : Job("This one", _kind) with { CountryCode = "MU" };
        await PublishAsync(one);

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "This one"));
    }

    /// <summary>
    /// Something can be published for people with the link, or be held until staff have looked at it. Its module
    /// publishes it again when everybody can find it, and again when it comes back on offer.
    /// </summary>
    [Theory]
    [InlineData(Homes)]
    [InlineData(Jobs)]
    [InlineData(Items)]
    public async Task What_nobody_can_find_yet_is_sent_once_they_can_and_never_again(string subject)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, subject, new Check("category", "equals", _kind));

        await PublishAsync(Thing(subject, isListedPublicly: false, isFirst: true));
        (await ToldAsync(seeker)).Should().BeEmpty();

        await PublishAsync(Thing(subject, isListedPublicly: true, isFirst: false));
        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "The one"));

        await PublishAsync(Thing(subject, isListedPublicly: true, isFirst: false));
        (await ToldAsync(seeker)).Should().ContainSingle("coming back on offer is not news a second time");
    }

    [Fact]
    public async Task An_alert_that_is_paused_is_not_told()
    {
        var seeker = await PersonAsync();
        var alert = await AlertAsync(seeker, Homes, new Check("neighbourhood", "includes", _town));

        await DataAsync(await seeker.Client.PatchAsJsonAsync(
            $"{Automations}/{alert}/status", new { status = "PAUSED" }, JsonOptions));

        await PublishAsync(Home("Two rooms"));

        (await ToldAsync(seeker)).Should().BeEmpty();
    }

    /// <summary>
    /// A member can ask for something else as well, and their history says what held an alert back. They have not
    /// heard of that home, so they can when it comes back on offer.
    /// </summary>
    [Fact]
    public async Task What_was_held_back_can_be_sent_when_it_comes_back_on_offer()
    {
        var seeker = await PersonAsync();
        var fits = new Check("category", "equals", _kind);
        var alert = await AlertAsync(seeker, Homes, fits, new Check("urgency", "equals", "high"));

        await PublishAsync(Thing(Homes, isListedPublicly: true, isFirst: true));

        (await ToldAsync(seeker)).Should().BeEmpty();
        (await RunsAsync(seeker, alert)).Should().ContainSingle()
            .Which.GetProperty("status").GetString().Should().Be("SKIPPED");

        await DataAsync(await seeker.Client.PatchAsJsonAsync(
            $"{Automations}/{alert}", new { conditions = new[] { fits } }, JsonOptions));
        await PublishAsync(Thing(Homes, isListedPublicly: true, isFirst: false));

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "The one"));
    }

    /// <summary>
    /// The same for one that went wrong: here it does something that the platform no longer can, and its owner puts
    /// that right.
    /// </summary>
    [Fact]
    public async Task What_went_wrong_can_be_sent_when_it_comes_back_on_offer()
    {
        var seeker = await PersonAsync();
        var alert = await AlertAsync(seeker, Homes, new Check("category", "equals", _kind));

        await Factory.ChangeAsync(db => db.Set<AutomationActionStep>()
            .Where(step => step.AutomationId == AutomationId.From(Guid.Parse(alert)))
            .ExecuteUpdateAsync(row => row.SetProperty(step => step.Key, "notify.pager")));
        await PublishAsync(Thing(Homes, isListedPublicly: true, isFirst: true));

        (await RunsAsync(seeker, alert)).Should().ContainSingle()
            .Which.GetProperty("status").GetString().Should().Be("FAILED");

        await DataAsync(await seeker.Client.PatchAsJsonAsync(
            $"{Automations}/{alert}",
            new { actions = new[] { new { key = "notify.self", parameters = "{}" } } },
            JsonOptions));
        await PublishAsync(Thing(Homes, isListedPublicly: true, isFirst: false));

        (await ToldAsync(seeker)).Should().Contain(new Message(AlertName, "The one"));
    }

    [Fact]
    public async Task An_alert_for_something_that_nobody_can_search_for_is_refused()
    {
        var seeker = await PersonAsync();

        var refused = await seeker.PostAsync(Automations, Automation(AlertName, NewMatch, "boats", [], "notify.self"));

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("is not something an automation can look for");
    }

    [Fact]
    public async Task An_alert_that_is_deleted_takes_what_it_found_with_it()
    {
        var seeker = await PersonAsync();
        var alert = await AlertAsync(seeker, Homes, new Check("category", "equals", _kind));
        var finder = SavedSearchMatch.FinderId(AutomationId.From(Guid.Parse(alert)));

        await PublishAsync(Home("Two rooms"));
        (await FoundAsync()).Should().Be(1);

        await DataAsync(await seeker.Client.DeleteAsync($"{Automations}/{alert}"));
        (await FoundAsync()).Should().Be(0);

        Task<int> FoundAsync() =>
            Factory.ReadAsync(db => db.Set<SavedSearchMatch>().CountAsync(row => row.SavedSearchId == finder));
    }

    // ── One piece of news, one message ──────────────────────────────────────────────────────

    /// <summary>
    /// The home is the news, as it is when two saved searches find it. The older alert speaks, unless only the
    /// other sends a push: that fills the inbox as well.
    /// </summary>
    [Theory]
    [InlineData("notify.self", "notify.self", true)]
    [InlineData("notify.self", "notify.push", false)]
    public async Task One_home_that_two_alerts_find_is_one_message(string older, string newer, bool isTheOlderHeard)
    {
        var seeker = await PersonAsync();
        var first = await AlertAsync(seeker, Homes, [new Check("neighbourhood", "includes", _town)], older);
        var second = await AlertAsync(seeker, Homes, [new Check("category", "equals", _kind)], newer);

        await PublishAsync(Home("Two rooms"));

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "Two rooms"));

        var (heard, silent) = isTheOlderHeard ? (first, second) : (second, first);
        (await OutcomeAsync(heard)).GetProperty("status").GetString().Should().NotBe("suppressed");

        var outcome = await OutcomeAsync(silent);
        outcome.GetProperty("status").GetString().Should().Be("suppressed", "it ran, and says why it sent nothing");
        outcome.GetProperty("suppressionReason").GetString()
            .Should().Be("Another of your alerts has told you about this already.");

        async Task<JsonElement> OutcomeAsync(string alert) =>
            (await RunsAsync(seeker, alert)).Should().ContainSingle().Subject
            .GetProperty("actionOutcomes").EnumerateArray().Should().ContainSingle().Subject;
    }

    /// <summary>
    /// A message is handed over at least once, so sometimes twice. That happens when a server stops halfway, which
    /// can be after it told the member and before it noted that it had.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_home_that_is_handed_over_twice_is_one_message(bool stoppedHalfway)
    {
        var seeker = await PersonAsync();
        var alert = await AlertAsync(seeker, Homes, new Check("neighbourhood", "includes", _town));
        var home = Home("Two rooms");

        await Factory.DeliverAsync(home);

        if (stoppedHalfway)
        {
            await Factory.ChangeAsync(async db => db.RemoveRange(
                await db.Set<SavedSearchMatch>().Where(row => row.MatchedItemId == home.ListingId).ToListAsync()));
        }

        await Factory.DeliverAsync(home);
        await Factory.DeliverAsync(home with { EventId = Guid.NewGuid(), IsFirstPublication = false });

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "Two rooms"));
        (await RunsAsync(seeker, alert)).Should().ContainSingle();
    }

    /// <summary>
    /// Whichever of the two says it the stronger way. A search with alerts at once is pushed, and so is an automation
    /// that was asked for a push. One that is asked for no more than the inbox adds nothing to either.
    /// </summary>
    [Theory]
    [InlineData("instant", "notify.self", "New match for " + SearchName)]
    [InlineData("instant", "notify.push", "New match for " + SearchName)]
    [InlineData("daily", "notify.self", "New match for " + SearchName)]
    [InlineData("daily", "notify.push", AlertName)]
    [InlineData("off", "notify.self", AlertName)]
    public async Task One_home_that_a_saved_search_and_an_alert_find_is_one_message(
        string frequency, string action, string expected)
    {
        var seeker = await PersonAsync();
        await SaveSearchAsync(seeker, Homes, new { accommodationType = _kind }, frequency);
        await AlertAsync(seeker, Homes, [new Check("neighbourhood", "includes", _town)], action);

        await PublishAsync(Home("Two rooms"));

        (await ToldAsync(seeker)).Should().Equal(new Message(expected, "Two rooms"));
    }

    // ── "Something new matches a search I saved" ────────────────────────────────────────────

    /// <summary>
    /// With no subject of its own, an automation is about the member's saved searches. It runs for what one of them
    /// finds, and somebody who has saved none is told nothing.
    /// </summary>
    [Fact]
    public async Task An_automation_about_saved_searches_runs_for_what_they_find()
    {
        var seeker = await PersonAsync();
        await SaveSearchAsync(seeker, Items, new { category = _kind }, "daily");
        var automation = await AlertAsync(seeker, subject: null, [], "notify.push");

        var stranger = await PersonAsync();
        var theirs = await AlertAsync(stranger, subject: null, [], "notify.push");

        await PublishAsync(Item("Brass lamp") with { CategoryKey = $"{_kind}-other" });
        await PublishAsync(Item("Road bike"));

        (await ToldAsync(seeker)).Should().Equal(new Message(AlertName, "Road bike"));
        (await RunsAsync(seeker, automation)).Should().ContainSingle();

        (await ToldAsync(stranger)).Should().BeEmpty();
        (await RunsAsync(stranger, theirs)).Should().BeEmpty();
    }

    // ── "Something I am watching is no longer available" ────────────────────────────────────

    /// <summary>What somebody watches is what an alert or a search of theirs has found, so nobody else is told.</summary>
    [Theory]
    [InlineData(Homes)]
    [InlineData(Items)]
    public async Task What_was_found_for_somebody_and_has_gone_is_said_once(string subject)
    {
        var seeker = await PersonAsync();
        var other = await PersonAsync();
        await WhenGoneAsync(seeker);
        await WhenGoneAsync(other);

        if (subject == Homes)
        {
            await AlertAsync(seeker, Homes, new Check("category", "equals", "apartment"));
        }
        else
        {
            await SaveSearchAsync(seeker, Items, new { category = "bicycles" }, "daily");
        }

        var title = $"The one {Guid.NewGuid():N}";
        var (owner, page) = await PutUpAsync(subject, title);
        (await ToldAsync(seeker)).Should().ContainSingle().Which.Body.Should().Be(title);

        await GoAsync(owner, page);

        var gone = new Message(GoneName, $"{title} is no longer available.");
        (await ToldAsync(seeker)).Should().HaveCount(2).And.EndWith(gone);
        (await ToldAsync(other)).Should().BeEmpty();
    }

    /// <summary>Sold is for good, but a home comes back on offer when its tenant leaves.</summary>
    [Fact]
    public async Task A_home_that_is_let_a_second_time_is_not_news()
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, Homes, new Check("category", "equals", "apartment"));
        await WhenGoneAsync(seeker);

        var (owner, page) = await PutUpAsync(Homes, $"The one {Guid.NewGuid():N}");
        await GoAsync(owner, page);
        (await ToldAsync(seeker)).Should().HaveCount(2);

        await DataAsync(await owner.PostAsync($"{page}/publish", new { }));
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Should().HaveCount(2, "it came back and went again, and neither is news twice");
    }

    [Theory]
    [InlineData("country", "equals", "MU", true)]
    [InlineData("neighbourhood", "includes", "Curepipe, Quatre Bornes", true)]
    [InlineData("category", "equals", "apartment", true)]
    [InlineData("country", "equals", "SM", false)]
    [InlineData("neighbourhood", "includes", "Curepipe", false)]
    [InlineData("category", "equals", "house", false)]
    public async Task What_has_gone_is_said_when_it_fits(string key, string how, string value, bool isSaid)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, Homes, new Check("category", "equals", "apartment"));
        await WhenGoneAsync(seeker, new Check(key, how, value));

        var (owner, page) = await PutUpAsync(Homes, $"The one {Guid.NewGuid():N}");
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Where(message => message.Title == GoneName).Should().HaveCount(isSaid ? 1 : 0);
    }

    /// <summary>What nobody asked about is not said, though an alert of theirs once found it.</summary>
    [Theory]
    [InlineData(Homes, true)]
    [InlineData(Items, false)]
    public async Task What_has_gone_is_said_to_who_asked_about_its_kind(string subject, bool isSaid)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, Homes, new Check("category", "equals", "apartment"));
        await AutomateAsync(seeker, GoneName, NoLongerAvailable, subject, [], "notify.self");

        var (owner, page) = await PutUpAsync(Homes, $"The one {Guid.NewGuid():N}");
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Where(message => message.Title == GoneName).Should().HaveCount(isSaid ? 1 : 0);
    }

    [Theory]
    [InlineData(Homes)]
    [InlineData(Items)]
    public async Task One_of_two_that_goes_leaves_one(string subject)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, subject, new Check("category", "equals", subject == Homes ? "apartment" : "bicycles"));
        await WhenGoneAsync(seeker);

        var takeOneAsync = await PutUpTwoAsync(subject);

        await takeOneAsync(await PersonAsync());
        (await ToldAsync(seeker)).Should().ContainSingle("there is one left").Which.Title.Should().Be(AlertName);

        await takeOneAsync(await PersonAsync());
        (await ToldAsync(seeker)).Should().HaveCount(2).And.Contain(message => message.Title == GoneName);
    }

    /// <summary>Our team took it down, and nothing more is said of it to people who saw it before.</summary>
    [Theory]
    [InlineData(Homes)]
    [InlineData(Items)]
    public async Task What_nobody_could_find_any_more_goes_unsaid(string subject)
    {
        var seeker = await PersonAsync();
        await AlertAsync(seeker, subject, new Check("category", "equals", subject == Homes ? "apartment" : "bicycles"));
        await WhenGoneAsync(seeker);

        var (owner, page) = await PutUpAsync(subject, $"The one {Guid.NewGuid():N}");
        (await ToldAsync(seeker)).Should().ContainSingle();

        await Factory.ChangeAsync(db => HideAsync(db, subject, Guid.Parse(page.Split('/')[^1])));
        await GoAsync(owner, page);

        (await ToldAsync(seeker)).Should().ContainSingle();
    }

    // ── Saved searches for homes ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("country", "MU")]
    [InlineData("city", "Flic en Flac")]
    [InlineData("region", "Black River")]
    [InlineData("neighbourhood", "La Résidence")]
    [InlineData("neighbourhood", "3f2504e0-4f89-41d3-9a0c-0305e82c3301")]
    public async Task A_saved_search_for_homes_finds_them_by_place(string key, string place)
    {
        var seeker = await PersonAsync();
        await SaveSearchAsync(
            seeker, Homes, new Dictionary<string, string> { [key] = place, ["accommodationType"] = _kind }, "instant");

        var home = Home("Two rooms") with
        {
            CityName = "Flic en Flac",
            NeighborhoodName = "La Résidence",
            RegionName = "Black River",
            NeighborhoodAreaId = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301")
        };

        await PublishAsync(home with
        {
            ListingId = Guid.NewGuid(),
            EventId = Guid.NewGuid(),
            Title = "Somewhere else",
            CountryCode = "SM",
            CityName = "Serravalle",
            RegionName = "Serravalle",
            NeighborhoodName = null,
            NeighborhoodAreaId = null
        });
        await PublishAsync(home);

        (await ToldAsync(seeker)).Should().Equal(new Message($"New match for {SearchName}", "Two rooms"));
    }

    // ── People, and what they ask for ───────────────────────────────────────────────────────

    private sealed record Check(string Key, string Operator, string Value);

    private sealed record Message(string Title, string Body);

    /// <summary>Somebody new. Whatever other tests left to be delivered is gone before they ask for anything.</summary>
    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        await Factory.DrainOutboxAsync();

        return Factory.Person(auth);
    }

    private static Task<string> AlertAsync(ListingPerson person, string subject, params Check[] checks) =>
        AlertAsync(person, subject, checks, "notify.self");

    private static Task<string> AlertAsync(ListingPerson person, string? subject, Check[] checks, string action) =>
        AutomateAsync(person, AlertName, NewMatch, subject, checks, action);

    private static Task<string> WhenGoneAsync(ListingPerson person, params Check[] checks) =>
        AutomateAsync(person, GoneName, NoLongerAvailable, subject: null, checks, "notify.self");

    private static async Task<string> AutomateAsync(
        ListingPerson person, string name, string trigger, string? subject, Check[] checks, string action) =>
        (await DataAsync(await person.PostAsync(Automations, Automation(name, trigger, subject, checks, action))))
        .GetProperty("id").GetString()!;

    /// <summary>What the app sends when somebody saves an automation, a ready-made one or their own.</summary>
    private static object Automation(string name, string trigger, string? subject, Check[] checks, string action) => new
    {
        name,
        source = "template",
        trigger = new
        {
            key = trigger,
            parameters = JsonSerializer.Serialize(
                subject is null ? [] : new Dictionary<string, string> { ["subject"] = subject })
        },
        conditions = checks,
        actions = new[] { new { key = action, parameters = "{}" } },
        status = "ACTIVE",
        idempotencyKey = Guid.NewGuid().ToString("N")
    };

    private static async Task SaveSearchAsync(ListingPerson person, string subject, object criteria, string frequency) =>
        await DataAsync(await person.PostAsync($"{Automations}/saved-searches", new
        {
            subject,
            name = SearchName,
            criteria = JsonSerializer.Serialize(criteria, JsonOptions),
            alertsEnabled = true,
            alertFrequency = frequency,
            watchFor = new[] { "newMatch" }
        }));

    /// <summary>What their alerts and searches have told them, oldest first.</summary>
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

    private static async Task<List<JsonElement>> RunsAsync(ListingPerson person, string automation) =>
        [.. (await person.GetAsync($"{Automations}/runs?automationId={automation}")).GetProperty("items").EnumerateArray()];

    // ── What comes up, and goes ─────────────────────────────────────────────────────────────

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

    /// <summary>Two homes in one building or two of the same thing, and how somebody rents or buys one.</summary>
    private async Task<Func<ListingPerson, Task>> PutUpTwoAsync(string subject)
    {
        var owner = await PersonAsync();
        var title = $"The pair {Guid.NewGuid():N}";

        if (subject == Homes)
        {
            await owner.LandlordAsync("Rose Hill Homes");
            var home = await owner.HomeAsync(title, units: 2);

            return tenant => tenant.RentAsync(owner, home);
        }

        await owner.SellerAsync("Rose Hill Cycles");
        var item = await owner.ItemAsync(title, quantity: 2);

        return buyer => buyer.BuyItemAsync(owner, item);
    }

    /// <summary>Our team takes it down.</summary>
    private static async Task HideAsync(DbContext db, string subject, Guid id)
    {
        const string why = "Somebody reported it.";

        if (subject == Homes)
        {
            var home = HousingListingId.From(id);
            (await db.Set<HousingListing>().AsTracking().SingleAsync(row => row.Id == home))
                .Hide(why, UserId.New(), DateTimeOffset.UtcNow);
        }
        else
        {
            var item = MarketplaceListingId.From(id);
            (await db.Set<MarketplaceListing>().AsTracking().SingleAsync(row => row.Id == item))
                .Hide(why, UserId.New(), DateTimeOffset.UtcNow);
        }
    }

    /// <summary>Its owner says that it is let, or sold.</summary>
    private static async Task GoAsync(ListingPerson owner, string page) => await DataAsync(await owner.PostAsync(
        $"{page}/{(page.StartsWith(Housing, StringComparison.Ordinal) ? "occupied" : "sold")}", new { }));

    private static async Task PostJobAsync(ListingPerson person, string title)
    {
        var employer = await DataAsync(await person.PostAsync("/api/v1/jobs/employers", new
        {
            displayName = $"The Integration Suite {title}",
            organizationType = "Company",
            countryCode = "SM"
        }));

        var job = await DataAsync(await person.PostAsync("/api/v1/jobs", new
        {
            employerId = employer.GetProperty("employerId").GetGuid(),
            title,
            summary = "Created by the integration suite.",
            description = "Full training is given, and the hours are regular.",
            categoryKey = "hospitality",
            jobType = "FullTime",
            experienceLevel = "Entry",
            countryCode = "SM",
            cityName = "Serravalle"
        }));

        await DataAsync(await person.PostAsync(
            $"/api/v1/jobs/{job.GetProperty("jobId").GetGuid()}/publish",
            new { closingAt = DateTimeOffset.UtcNow.AddDays(14) }));
    }

    private async Task PublishAsync(IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await Factory.DrainOutboxAsync();
    }

    /// <summary>One and the same thing, said again each time its module has something to say about it.</summary>
    private IIntegrationEvent Thing(string subject, bool isListedPublicly, bool isFirst) => subject switch
    {
        Homes => Home("The one") with { ListingId = _theOne, IsListedPublicly = isListedPublicly, IsFirstPublication = isFirst },
        Jobs => Job("The one", _kind) with { JobId = _theOne, IsListedPublicly = isListedPublicly, IsFirstPublication = isFirst },
        _ => Item("The one") with { ListingId = _theOne, IsListedPublicly = isListedPublicly, IsFirstPublication = isFirst }
    };

    private HousingPublishedIntegrationEvent Home(string title)
    {
        var id = Guid.NewGuid();

        return new HousingPublishedIntegrationEvent
        {
            ListingId = id,
            LandlordId = Guid.NewGuid(),
            LandlordName = "Rose Hill Homes",
            LandlordKind = "Individual",
            IsLandlordVerified = false,
            Title = title,
            Slug = $"home-{id:N}",
            AccommodationTypeKey = _kind,
            IsRentDisclosed = true,
            RentAmount = 15_000m,
            CurrencyCode = "MUR",
            RentPeriod = "PerMonth",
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
            CityName = _town,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true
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
            CountryCode = "SM",
            WorkplaceType = "OnSite",
            JobType = "FullTime",
            ExperienceLevel = "Entry",
            OffersVisaSponsorship = false,
            OffersRelocationAssistance = false,
            IsSalaryDisclosed = false,
            VacancyCount = 1,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true
        };
    }

    private ListingPublishedIntegrationEvent Item(string title)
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
            CategoryKey = _kind,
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
            PublishedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true
        };
    }
}
