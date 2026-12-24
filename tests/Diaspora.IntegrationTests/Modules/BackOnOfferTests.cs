using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides.Domain.CountryContext;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A home, a listing or a job that went off the market goes back on offer when its owner publishes it again
/// (23 Dec 2026).
/// <para>
/// They could not do that. A listing that had run out after its 60 days, and a job whose closing date had passed,
/// were refused with a later date as well as without one. A home that had been let came back with nothing free:
/// nobody found it or could ask for it, and its landlord could not mark it let again.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class BackOnOfferTests : PooledIdentityTestBase
{
    private const string Home = "home";
    private const string Listing = "listing";
    private const string Job = "job";

    // San Marino, where no other test has anything: a page of suggestions holds a hundred.
    private const string Country = "SM";
    private const string Category = "bicycles";

    private static readonly Dictionary<string, (string Route, string Id, string Subject)> Kinds = new()
    {
        [Home] = ($"{ListingsTestDriver.Housing}/listings", "id", "housing"),
        [Listing] = ($"{ListingsTestDriver.Marketplace}/listings", "listingId", "marketplace"),
        [Job] = ("/api/v1/jobs", "jobId", "jobs")
    };

    public BackOnOfferTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Going off, and coming back ──────────────────────────────────────────────────────────

    /// <summary>One request, whatever happened to it, and then it is on offer like any other.</summary>
    [Theory]
    [InlineData(Listing, "never published")]
    [InlineData(Listing, "ran out")]
    [InlineData(Listing, "ran out a moment ago")]
    [InlineData(Listing, "archived, restored")]
    [InlineData(Listing, "ran out, archived, restored")]
    [InlineData(Job, "never published")]
    [InlineData(Job, "ran out")]
    [InlineData(Job, "ran out a moment ago")]
    [InlineData(Job, "closed")]
    [InlineData(Job, "ran out, archived")]
    [InlineData(Home, "never published")]
    [InlineData(Home, "let")]
    [InlineData(Home, "a tenant moved in")]
    [InlineData(Home, "taken off for a while")]
    [InlineData(Home, "let, archived, restored")]
    public async Task What_went_off_offer_is_back_when_its_owner_publishes_it(string kind, string what)
    {
        var thing = await DraftAsync(kind);

        if (what != "never published")
        {
            await PublishAsync(thing);
            await HappenAsync(thing, what);
        }

        (await PublishAgainAsync(thing)).GetProperty(Kinds[kind].Id).GetGuid().Should().Be(thing.Id);

        (await RefusalAsync(thing)).Should().Match<Refusal>(
            answer => answer.Status == HttpStatusCode.Conflict && answer.Code.EndsWith("already-published"),
            "it is on offer now");

        var stranger = await PersonAsync();
        (await IsFoundAsync(stranger, thing)).Should().BeTrue();
        await AskForAsync(stranger, thing);
    }

    [Fact]
    public async Task A_listing_that_comes_back_has_its_offers_and_whoever_saved_it()
    {
        var item = await OnOfferAsync(Listing);
        var buyer = await PersonAsync();
        var offer = await buyer.MakeOfferAsync(item.Id);
        await buyer.SaveItemAsync(item.Id, "For the spring.");

        await HappenAsync(item, "ran out");
        await PublishAgainAsync(item);

        var saved = (await buyer.GetAsync($"{ListingsTestDriver.Marketplace}/saved"))
            .GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        saved.GetProperty("listing").GetProperty("listingId").GetGuid().Should().Be(item.Id);
        saved.GetProperty("note").GetString().Should().Be("For the spring.");

        await item.Owner.SettleOfferAsync(offer, "Accept");
    }

    [Fact]
    public async Task A_job_that_comes_back_has_whoever_applied_for_it()
    {
        var job = await OnOfferAsync(Job);
        var applicant = await PersonAsync();
        await AskForAsync(applicant, job);

        await HappenAsync(job, "ran out");
        await PublishAgainAsync(job);

        var page = await applicant.GetAsync(job.Page);
        page.GetProperty("hasApplied").GetBoolean().Should().BeTrue();
        page.GetProperty("engagement").GetProperty("applicationCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task A_home_that_comes_back_can_be_let_again()
    {
        var home = await OnOfferAsync(Home);

        for (var tenancy = 0; tenancy < 3; tenancy++)
        {
            await HappenAsync(home, "let");
            (await StatusAsync(home)).Should().Be("Occupied");

            await PublishAgainAsync(home);
            (await StatusAsync(home)).Should().Be("Available");
        }
    }

    /// <summary>
    /// It can be asked for before the day it is free, and is on offer again when nothing comes of that.
    /// </summary>
    [Fact]
    public async Task A_home_that_comes_back_for_a_later_day_can_be_asked_for()
    {
        var home = await OnOfferAsync(Home);
        await HappenAsync(home, "let");
        await PublishAgainAsync(home, new { availableFrom = InDays(15) });
        (await StatusAsync(home)).Should().Be("Published");

        var seeker = await PersonAsync();
        var request = await seeker.AskForHomeAsync(home.Id);
        (await StatusAsync(home)).Should().Be("Reserved");

        await seeker.MoveRequestAsync(request, "Cancel");
        (await StatusAsync(home)).Should().Be("Published");
    }

    // ── Until when ──────────────────────────────────────────────────────────────────────────

    /// <summary>A date still ahead stays. One that has passed makes way for the usual 60 days.</summary>
    [Theory]
    [InlineData("ran out", null, 60)]
    [InlineData("ran out", 10, 10)]
    [InlineData("archived, restored", null, 25)]
    [InlineData("archived, restored", 10, 10)]
    public async Task The_seller_reads_until_when_a_listing_is_shown(string what, int? asked, int shown)
    {
        var item = await DraftAsync(Listing);
        await PublishAsync(item, new { expiresAt = DateTimeOffset.UtcNow.AddDays(25) });
        await HappenAsync(item, what);

        var back = await PublishAgainAsync(item, asked is { } days ? new { expiresAt = InDays(days) } : null);

        back.GetProperty("expiresAt").GetDateTimeOffset().Should().BeCloseTo(InDays(shown), TimeSpan.FromMinutes(10));
        back.GetProperty("status").GetString().Should().Be("Active");
    }

    /// <summary>A job has no usual time: without a date it is open until its employer closes it.</summary>
    [Theory]
    [InlineData("ran out", null, null)]
    [InlineData("ran out", 10, 10)]
    [InlineData("closed", null, 14)]
    [InlineData("closed", 10, 10)]
    public async Task An_employer_reads_until_when_a_job_is_open(string what, int? asked, int? open)
    {
        var job = await OnOfferAsync(Job);
        await HappenAsync(job, what);

        var back = await PublishAgainAsync(job, asked is { } days ? new { closingAt = InDays(days) } : null);

        back.GetProperty("status").GetString().Should().Be("Open");

        if (open is { } expected)
        {
            back.GetProperty("closingAt").GetDateTimeOffset()
                .Should().BeCloseTo(InDays(expected), TimeSpan.FromMinutes(10));
        }
        else
        {
            back.TryGetProperty("closingAt", out var closing).Should().Be(closing.ValueKind == JsonValueKind.Null);
        }
    }

    // ── What is refused ─────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Listing, "expiresAt", "marketplace.listing.expiry.in-past")]
    [InlineData(Job, "closingAt", "jobs.posting.closing-date.in-past")]
    public async Task A_date_that_has_passed_is_refused_and_it_stays_off(string kind, string field, string code)
    {
        var thing = await OnOfferAsync(kind);
        await HappenAsync(thing, "ran out");

        var answer = await RefusalAsync(thing, new Dictionary<string, object> { [field] = InDays(-1) });

        answer.Status.Should().Be(HttpStatusCode.BadRequest);
        answer.Code.Should().Be(code);
        (await StatusAsync(thing)).Should().Be("Expired");
    }

    [Theory]
    [InlineData(Listing, "sold", "marketplace.listing.sold", "Sold")]
    [InlineData(Listing, "sold, archived, restored", "marketplace.listing.sold", "Draft")]
    [InlineData(Job, "filled", "jobs.posting.filled", "Filled")]
    [InlineData(Job, "filled, archived", "jobs.posting.filled", "Archived")]
    public async Task What_is_sold_or_filled_stays_that_way(string kind, string what, string code, string status)
    {
        var thing = await OnOfferAsync(kind);
        await HappenAsync(thing, what);

        var answer = await RefusalAsync(thing);

        answer.Status.Should().Be(HttpStatusCode.Conflict);
        answer.Code.Should().Be(code);
        (await StatusAsync(thing)).Should().Be(status);
    }

    /// <summary>Nobody could find it, and its owner would read that it is on offer.</summary>
    [Theory]
    [InlineData(Home, "let", "housing.listing.held-by-staff")]
    [InlineData(Listing, "ran out", "marketplace.listing.held-by-staff")]
    [InlineData(Job, "ran out", "jobs.posting.held-by-staff")]
    [InlineData(Job, "closed, archived", "jobs.posting.held-by-staff")]
    public async Task What_our_team_has_hidden_stays_off(string kind, string what, string code)
    {
        var thing = await OnOfferAsync(kind);
        await HappenAsync(thing, $"{what}, hidden by our team");
        var status = await StatusAsync(thing);

        var answer = await RefusalAsync(thing);

        answer.Status.Should().Be(HttpStatusCode.Conflict);
        answer.Code.Should().Be(code);
        answer.Words.Should().StartWith("Our team has hidden this");
        (await StatusAsync(thing)).Should().Be(status);
    }

    /// <summary>So its page does not offer what is always refused.</summary>
    [Theory]
    [InlineData("closed, archived", false, false)]
    [InlineData("filled, archived", true, false)]
    [InlineData("closed, hidden by our team", false, true)]
    public async Task An_employer_reads_why_a_job_stays_off(string what, bool isFilled, bool isHidden)
    {
        var job = await OnOfferAsync(Job);
        await HappenAsync(job, what);

        var page = await job.Owner.GetAsync(job.Page);

        (page.TryGetProperty("filledAt", out var filled) && filled.ValueKind != JsonValueKind.Null)
            .Should().Be(isFilled);
        page.GetProperty("isHeldByStaff").GetBoolean().Should().Be(isHidden);
    }

    /// <summary>It is on offer: people can look round, and are next if the request falls through.</summary>
    [Fact]
    public async Task A_home_that_somebody_has_asked_for_is_still_on_offer()
    {
        var home = await OnOfferAsync(Home);
        await AskForAsync(await PersonAsync(), home);

        (await RefusalAsync(home)).Code.Should().Be("housing.listing.already-published");
        (await StatusAsync(home)).Should().Be("Reserved");
    }

    [Fact]
    public async Task A_home_that_cannot_be_published_yet_says_what_it_needs()
    {
        var home = await DraftAsync(Home);
        var photo = (await home.Owner.GetAsync(home.Page)).GetProperty("media")[0].GetProperty("mediaId").GetGuid();
        (await home.Owner.Client.DeleteAsync($"{home.Page}/media/{photo}")).IsSuccessStatusCode.Should().BeTrue();

        var answer = await RefusalAsync(home);

        answer.Code.Should().Be("housing.listing.not-publishable");
        answer.Words.Should().Contain("photograph");
    }

    /// <summary>
    /// A simple job closes when its work is over, so one that ran out needs another day for the work. That comes with
    /// the publication, because a job that was removed cannot be edited.
    /// </summary>
    [Theory]
    [InlineData("ran out")]
    [InlineData("ran out, archived")]
    public async Task A_simple_job_whose_work_is_over_asks_for_another_day(string what)
    {
        var job = await OnOfferAsync(Job, simple: true);
        await HappenAsync(job, what);

        var answer = await RefusalAsync(job);
        answer.Code.Should().Be("jobs.posting.schedule-over");
        answer.Words.Should().Contain("another day");
        (await RefusalAsync(job, new { startsOn = Day(-5) })).Code.Should().Be("jobs.posting.schedule-invalid");

        var day = Day(7);
        var back = await PublishAgainAsync(job, new { startsOn = day });

        back.GetProperty("startsOn").Deserialize<DateOnly>().Should().Be(day);
        back.GetProperty("lengthAmount").GetInt32().Should().Be(2, "it is the same work");
        DateOnly.FromDateTime(back.GetProperty("closingAt").GetDateTimeOffset().UtcDateTime)
            .Should().Be(day.AddDays(2));
        await AskForAsync(await PersonAsync(), job);
    }

    // ── Where its owner finds it ────────────────────────────────────────────────────────────

    /// <summary>
    /// A job is put back on its page, and their own list is the way there. A draft, and one that was removed or
    /// hidden, was on no list once there were five newer ones.
    /// </summary>
    [Theory]
    [InlineData("never published", false)]
    [InlineData("closed", true)]
    [InlineData("closed, archived", false)]
    [InlineData("hidden by our team", false)]
    public async Task An_employer_finds_each_of_their_jobs(string what, bool isForEverybody)
    {
        var job = await DraftAsync(Job);

        if (what != "never published")
        {
            await PublishAsync(job);
            await HappenAsync(job, what);
        }

        (await JobsOfAsync(job.Owner, job)).Should().Equal(job.Id);
        (await JobsOfAsync(await PersonAsync(), job)).Should().HaveCount(isForEverybody ? 1 : 0);
        (await JobsOfAsync(job.Owner, job, openOnly: true)).Should().BeEmpty("that is what everybody is shown");
    }

    /// <summary>A draft has no day of publication, and the next page began after the last one's.</summary>
    [Theory]
    [InlineData(Home)]
    [InlineData(Listing)]
    [InlineData(Job)]
    public async Task An_owner_reads_on_past_a_draft(string kind)
    {
        var oldest = await DraftAsync(kind);
        var published = await DraftAsync(kind, beside: oldest);
        await PublishAsync(published);
        var draft = await DraftAsync(kind, beside: oldest);
        var newest = await DraftAsync(kind, beside: oldest);
        await PublishAsync(newest);

        (await MineAsync(oldest, pageSize: 1)).Should().Equal(newest.Id, draft.Id, published.Id, oldest.Id);
    }

    // ── Who hears of it ─────────────────────────────────────────────────────────────────────

    /// <summary>It is not news a second time, and it is suggested again.</summary>
    [Theory]
    [InlineData(Listing, "ran out")]
    [InlineData(Job, "ran out")]
    [InlineData(Job, "closed")]
    [InlineData(Home, "let")]
    public async Task A_saved_search_sends_it_once_and_it_is_suggested_again(string kind, string what)
    {
        var seeker = await PersonAsync();
        await Factory.DrainOutboxAsync();
        await WatchAsync(seeker, kind);

        var thing = await OnOfferAsync(kind);
        (await IsSuggestedAsync(seeker, thing)).Should().BeTrue();
        (await AlertsAsync(seeker, thing)).Should().Be(1);

        await HappenAsync(thing, what);
        (await IsSuggestedAsync(seeker, thing)).Should().BeFalse();

        await PublishAgainAsync(thing);
        (await IsSuggestedAsync(seeker, thing)).Should().BeTrue();
        (await AlertsAsync(seeker, thing)).Should().Be(1);
    }

    /// <summary>It lost one each time: taking a listing down took it off the count, and only the first time added it.</summary>
    [Fact]
    public async Task A_category_counts_a_listing_that_comes_back()
    {
        var item = await DraftAsync(Listing);
        var others = await CountInCategoryAsync();

        await PublishAsync(item);
        (await CountInCategoryAsync()).Should().Be(others + 1);

        for (var time = 0; time < 2; time++)
        {
            await HappenAsync(item, "archived, restored");
            (await CountInCategoryAsync()).Should().Be(others);

            await PublishAgainAsync(item);
            (await CountInCategoryAsync()).Should().Be(others + 1);
        }

        await HappenAsync(item, "ran out");
        await PublishAgainAsync(item);
        (await CountInCategoryAsync()).Should().Be(others + 1);
    }

    /// <summary>
    /// Homes that are let are taken off the number of homes a country has. One that came back was not added again.
    /// </summary>
    [Theory]
    [InlineData("let", 0)]
    [InlineData("let, archived, restored", 0)]
    [InlineData("taken off for a while", 1)]
    public async Task A_country_counts_a_home_that_comes_back(string what, int meanwhile)
    {
        var home = await DraftAsync(Home);
        var others = await HomesInCountryAsync();

        await PublishAsync(home);
        (await HomesInCountryAsync()).Should().Be(others + 1);

        for (var time = 0; time < 2; time++)
        {
            await HappenAsync(home, what);
            (await HomesInCountryAsync()).Should().Be(others + meanwhile);

            await PublishAgainAsync(home);
            (await HomesInCountryAsync()).Should().Be(others + 1);
        }
    }

    // ── What people do ──────────────────────────────────────────────────────────────────────

    private sealed record Thing(string Kind, Guid Id, string Title, ListingPerson Owner)
    {
        public string Page => $"{Kinds[Kind].Route}/{Id}";
    }

    private sealed record Refusal(HttpStatusCode Status, string Code, string Words);

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>With everything it needs to be published. It can be the same owner's as another.</summary>
    private async Task<Thing> DraftAsync(string kind, bool simple = false, Thing? beside = null)
    {
        var owner = beside?.Owner ?? await PersonAsync();
        var title = $"Test {Guid.NewGuid():N}";
        var (route, id, _) = Kinds[kind];
        var created = await SendAsync(owner, route, await DetailsAsync(kind, owner, title, simple, beside));

        return new Thing(kind, created.GetProperty(id).GetGuid(), title, owner);
    }

    private async Task<Thing> OnOfferAsync(string kind, bool simple = false)
    {
        var thing = await DraftAsync(kind, simple);
        await PublishAsync(thing, kind == Job && !simple ? new { closingAt = InDays(14) } : null);

        return thing;
    }

    private static async Task<object> DetailsAsync(
        string kind, ListingPerson owner, string title, bool simple, Thing? beside)
    {
        const string summary = "Created by the integration suite.";

        switch (kind)
        {
            case Home:
                if (beside is null)
                {
                    await owner.LandlordAsync("The Integration Suite");
                }

                return new
                {
                    title,
                    summary,
                    accommodationTypeKey = "apartment",
                    rentAmount = 15_000m,
                    currencyCode = "MUR",
                    rentPeriod = "PerMonth",
                    bedrooms = 1,
                    bathrooms = 1m,
                    countryCode = Country,
                    cityName = "Serravalle",
                    media = new[] { new { mediaId = Guid.NewGuid(), role = "Cover" } }
                };

            case Listing:
                if (beside is null)
                {
                    await owner.SellerAsync("The Integration Suite");
                }

                return new
                {
                    title,
                    summary,
                    description = "One owner, recently serviced.",
                    categoryKey = Category,
                    listingType = "Negotiable",
                    condition = "Good",
                    price = 7_500m,
                    currency = "MUR",
                    isNegotiable = true,
                    countryCode = Country,
                    cityName = "Serravalle",
                    offersPickup = true,
                    mediaIds = new[] { Guid.NewGuid() }
                };

            default:
                var employer = beside is not null
                    ? await EmployerAsync(beside)
                    : (await SendAsync(owner, "/api/v1/jobs/employers", new
                    {
                        displayName = $"The Integration Suite {title}",
                        organizationType = "Company",
                        countryCode = Country
                    })).GetProperty("employerId").GetGuid();

                return new
                {
                    employerId = employer,
                    title,
                    summary,
                    description = "Full training is given, and the hours are regular.",
                    categoryKey = "hospitality",
                    jobType = "FullTime",
                    experienceLevel = "Entry",
                    countryCode = Country,
                    cityName = "Serravalle",
                    postingMode = simple ? "Simple" : null,
                    startsOn = simple ? Day(7) : (DateOnly?)null,
                    lengthAmount = simple ? 2 : (int?)null,
                    lengthUnit = simple ? "Days" : null
                };
        }
    }

    private static Task<JsonElement> PublishAsync(Thing thing, object? how = null) =>
        SendAsync(thing.Owner, $"{thing.Page}/publish", how ?? new { });

    /// <summary>The same request. A name of its own, because it is what these tests are about.</summary>
    private static Task<JsonElement> PublishAgainAsync(Thing thing, object? how = null) => PublishAsync(thing, how);

    /// <summary>Publishes it, which should not work, and answers with what its owner is told.</summary>
    private static async Task<Refusal> RefusalAsync(Thing thing, object? how = null)
    {
        using var response = await thing.Owner.PostAsync($"{thing.Page}/publish", how ?? new { });
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeFalse(body);

        using var problem = JsonDocument.Parse(body);

        return new Refusal(
            response.StatusCode,
            problem.RootElement.GetProperty("code").GetString()!,
            problem.RootElement.GetProperty("detail").GetString()!);
    }

    private static Task AskForAsync(ListingPerson person, Thing thing) => thing.Kind switch
    {
        Home => person.AskForHomeAsync(thing.Id),
        Listing => person.MakeOfferAsync(thing.Id),
        _ => SendAsync(person, $"{thing.Page}/apply", new { })
    };

    /// <summary>One thing after another, each as its owner or the platform does it.</summary>
    private async Task HappenAsync(Thing thing, string what)
    {
        foreach (var step in what.Split(", "))
        {
            await (step switch
            {
                "ran out" => RunOutAsync(thing, isNoticed: true),
                "ran out a moment ago" => RunOutAsync(thing, isNoticed: false),
                "closed" => SendAsync(thing.Owner, $"{thing.Page}/close", new { outcome = "withdrawn" }),
                "filled" => SendAsync(thing.Owner, $"{thing.Page}/close", new { outcome = "filled" }),
                "sold" => SendAsync(thing.Owner, $"{thing.Page}/sold", new { }),
                "let" => SendAsync(thing.Owner, $"{thing.Page}/occupied", new { }),
                "a tenant moved in" => (await PersonAsync()).RentAsync(thing.Owner, thing.Id),
                "taken off for a while" => SendAsync(thing.Owner, $"{thing.Page}/archive", new { temporarily = true }),
                "archived" => SendAsync(thing.Owner, $"{thing.Page}/archive", new { }),
                "restored" => SendAsync(thing.Owner, $"{thing.Page}/restore", new { }),
                "hidden by our team" => HideAsync(thing),
                _ => throw new ArgumentOutOfRangeException(nameof(what), step, "Not something that happens to it.")
            });
        }
    }

    /// <summary>Until our team has looked at it, whatever its owner does with it.</summary>
    private Task HideAsync(Thing thing) => Factory.ChangeAsync(async db =>
    {
        const string reason = "Somebody reported it.";
        var now = DateTimeOffset.UtcNow;

        switch (thing.Kind)
        {
            case Home:
                var home = HousingListingId.From(thing.Id);
                (await db.Set<HousingListing>().AsTracking().SingleAsync(row => row.Id == home))
                    .Hide(reason, UserId.New(), now);
                break;

            case Listing:
                var item = MarketplaceListingId.From(thing.Id);
                (await db.Set<MarketplaceListing>().AsTracking().SingleAsync(row => row.Id == item))
                    .Hide(reason, UserId.New(), now);
                break;

            default:
                var job = JobPostingId.From(thing.Id);
                (await db.Set<JobPosting>().AsTracking().SingleAsync(row => row.Id == job))
                    .Hide(reason, UserId.New(), now);
                break;
        }
    });

    /// <summary>
    /// Its last day was yesterday, which the platform notices within a quarter of an hour. The work of a simple job
    /// was then too, and whatever suggests it has the same last day.
    /// </summary>
    private Task RunOutAsync(Thing thing, bool isNoticed) => Factory.ChangeAsync(async db =>
    {
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? yesterday = now.AddDays(-1);

        await db.Set<RecommendationCandidate>().Where(entry => entry.Target.TargetId == thing.Id)
            .ExecuteUpdateAsync(row => row.SetProperty(entry => entry.ExpiresAt, yesterday));

        if (thing.Kind == Job)
        {
            var id = JobPostingId.From(thing.Id);
            DateOnly? before = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-3);

            await db.Set<JobPosting>().Where(job => job.Id == id)
                .ExecuteUpdateAsync(row => row.SetProperty(job => job.ClosingAt, yesterday));
            await db.Set<JobPosting>().Where(job => job.Id == id && job.StartsOn != null)
                .ExecuteUpdateAsync(row => row.SetProperty(job => job.StartsOn, before));

            if (isNoticed)
            {
                (await db.Set<JobPosting>().AsTracking().SingleAsync(job => job.Id == id)).Expire(now);
            }
        }
        else
        {
            var id = MarketplaceListingId.From(thing.Id);

            await db.Set<MarketplaceListing>().Where(item => item.Id == id)
                .ExecuteUpdateAsync(row => row.SetProperty(item => item.ExpiresAt, yesterday));

            if (isNoticed)
            {
                (await db.Set<MarketplaceListing>().AsTracking().SingleAsync(item => item.Id == id)).Expire(now);
            }
        }
    });

    private static Task<JsonElement> WatchAsync(ListingPerson person, string kind)
    {
        object criteria = kind == Home ? new { accommodationType = "apartment" } : new { country = Country };

        return SendAsync(person, "/api/v1/automations/saved-searches", new
        {
            subject = Kinds[kind].Subject,
            name = "San Marino",
            criteria = JsonSerializer.Serialize(criteria, JsonOptions),
            alertsEnabled = true,
            alertFrequency = "instant",
            watchFor = new[] { "newMatch" }
        });
    }

    private static async Task<JsonElement> SendAsync(ListingPerson person, string path, object body) =>
        await DataAsync(await person.PostAsync(path, body));

    // ── What people see ─────────────────────────────────────────────────────────────────────

    private static async Task<string?> StatusAsync(Thing thing) =>
        (await thing.Owner.GetAsync(thing.Page)).GetProperty("status").GetString();

    private static async Task<bool> IsFoundAsync(ListingPerson person, Thing thing)
    {
        var page = thing.Kind switch
        {
            Home => await person.GetAsync($"{ListingsTestDriver.Housing}/search?query={Uri.EscapeDataString(thing.Title)}"),
            Listing => await SendAsync(person, $"{ListingsTestDriver.Marketplace}/search", new { text = thing.Title }),
            _ => await SendAsync(person, "/api/v1/jobs/search", new { query = thing.Title })
        };

        return Ids(page.GetProperty("items"), Kinds[thing.Kind].Id).Contains(thing.Id);
    }

    private static async Task<Guid> EmployerAsync(Thing job) =>
        (await job.Owner.GetAsync(job.Page)).GetProperty("employer").GetProperty("employerId").GetGuid();

    /// <summary>All that this person finds of the employer of a job, page after page.</summary>
    private static async Task<List<Guid>> JobsOfAsync(
        ListingPerson person, Thing job, bool openOnly = false, int pageSize = 50)
    {
        var employerId = await EmployerAsync(job);

        return await PageAfterPageAsync(Job, cursor => SendAsync(
            person, "/api/v1/jobs/search", new { employerId, openOnly, cursor, limit = pageSize }));
    }

    /// <summary>All that an owner finds of their own, page after page.</summary>
    private static Task<List<Guid>> MineAsync(Thing thing, int pageSize) => thing.Kind == Job
        ? JobsOfAsync(thing.Owner, thing, pageSize: pageSize)
        : PageAfterPageAsync(thing.Kind, cursor => thing.Owner.GetAsync(
            $"{Kinds[thing.Kind].Route}/mine?limit={pageSize}"
            + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}")));

    private static async Task<List<Guid>> PageAfterPageAsync(string kind, Func<string?, Task<JsonElement>> read)
    {
        var found = new List<Guid>();
        string? cursor = null;

        do
        {
            var page = await read(cursor);
            found.AddRange(Ids(page.GetProperty("items"), Kinds[kind].Id));
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null && found.Count < 20);

        return found;
    }

    private async Task<bool> IsSuggestedAsync(ListingPerson person, Thing thing)
    {
        await Factory.DrainOutboxAsync();

        var page = await person.GetAsync(
            $"/api/v1/recommendations/{Kinds[thing.Kind].Subject}?country={Country}&limit=100&refresh=true");

        return Ids(page.GetProperty("items"), "targetId").Contains(thing.Id);
    }

    /// <summary>How often their saved search has told them of it.</summary>
    private async Task<int> AlertsAsync(ListingPerson person, Thing thing) =>
        (await Factory.NoticesAsync(person.Id)).Count(notice =>
            notice.Title == "New match for San Marino" && notice.Body == thing.Title);

    private async Task<int> CountInCategoryAsync() =>
        (await DataAsync(await HttpClient.GetAsync($"{ListingsTestDriver.Marketplace}/categories"))).EnumerateArray()
            .Single(category => category.GetProperty("key").GetString() == Category)
            .GetProperty("listingCount").GetInt32();

    /// <summary>What the country's page calls "Homes available".</summary>
    private async Task<int> HomesInCountryAsync()
    {
        await Factory.DrainOutboxAsync();

        var country = await Factory.ReadAsync(db => db.Set<CountryContextSummary>().AsNoTracking()
            .SingleOrDefaultAsync(summary => summary.CountryCode == Country));

        return country?.CountOf(CountryContextKind.Housing) ?? 0;
    }

    private static DateTimeOffset InDays(int days) => DateTimeOffset.UtcNow.AddDays(days);

    private static DateOnly Day(int days) => DateOnly.FromDateTime(InDays(days).UtcDateTime);

    private static List<Guid> Ids(JsonElement items, string name) =>
        [.. items.EnumerateArray().Select(item => item.GetProperty(name).GetGuid())];
}
