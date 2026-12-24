using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Infrastructure.Hosting;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A suggestion says that somebody is verified while their check stands, and at no other time (24 Dec 2026). From the
/// ask to what a member who does not know them is suggested, over HTTP.
/// <para>
/// Recommendations keeps a copy of the badge of whoever published a thing. How good the thing is thought to be is
/// worked out from the same answer, so the two are always read together here.
/// </para>
/// <para>
/// A country for each test keeps the pages short: this database is shared.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class SuggestionBadgesFollowChecksTests : TrustOutcomeTestBase
{
    // What somebody publishes: a landlord a home, a shop a listing and an organisation an event.
    private const string Home = "home";
    private const string Listing = "listing";
    private const string Event = "event";

    private const string HousingRoot = "/api/v1/housing";
    private const string MarketplaceRoot = "/api/v1/marketplace";
    private const string CommunityLifeRoot = "/api/v1/community-life";

    public SuggestionBadgesFollowChecksTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── While it stands ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// One is published before the check is approved and one after it. The first hears of it from the decision, and the
    /// second from its own publication.
    /// </summary>
    [Theory]
    [InlineData(Home, "GD")]
    [InlineData(Listing, "DM")]
    [InlineData(Event, "LC")]
    public async Task What_somebody_published_has_a_badge_while_their_check_stands(string kind, string country)
    {
        var stranger = await MemberAsync();
        var publisher = await PublisherAsync(kind, country);
        var before = await PublishedAsync(publisher);

        (await ShownAsync(stranger, before)).Should().Be(Unverified(kind), "nobody has decided anything yet");

        var check = await AskAsync(publisher);
        await DecideAsync(check, Approve);
        var after = await PublishedAsync(publisher);

        (await ShownAsync(stranger, before)).Should().Be(Verified(kind));
        (await ShownAsync(stranger, after)).Should().Be(Verified(kind));

        await DecideAsync(check, Withdraw);

        (await ShownAsync(stranger, before)).Should().Be(Unverified(kind));
        (await ShownAsync(stranger, after)).Should().Be(Unverified(kind));
    }

    /// <summary>
    /// The check is the organisation's. Whoever runs it can hold an event of their own as well, and says nothing there
    /// that anybody has checked.
    /// </summary>
    [Fact]
    public async Task An_organisation_has_a_badge_and_what_its_creator_does_alone_has_none()
    {
        var stranger = await MemberAsync();
        var organisation = await PublisherAsync(Event, "VC");
        var page = new Thing("organizations", organisation.Country, organisation.Id);
        var alone = await PublishedAsync(organisation, alone: true);

        (await ShownAsync(stranger, page)).Should().Be(new Shown(false, 0.4m));

        var check = await AskAsync(organisation);
        await DecideAsync(check, Approve);

        (await ShownAsync(stranger, page)).Should().Be(new Shown(true, 0.75m));
        (await ShownAsync(stranger, alone)).Should().Be(Unverified(Event));

        await DecideAsync(check, Withdraw);

        (await ShownAsync(stranger, page)).Should().Be(new Shown(false, 0.4m));
    }

    /// <summary>
    /// A home and an item for sale have a check of their own, which is on their own page. A suggestion says who stands
    /// behind something, as a page of search results does.
    /// </summary>
    [Theory]
    [InlineData(Home, "KN")]
    [InlineData(Listing, "AD")]
    public async Task A_check_on_the_thing_itself_says_nothing_about_who_published_it(string kind, string country)
    {
        var stranger = await MemberAsync();
        var publisher = await PublisherAsync(kind, country);
        var thing = await PublishedAsync(publisher);

        var own = await AskAsync(
            publisher.Person,
            $"{(kind == Home ? HousingRoot : MarketplaceRoot)}/listings/{thing.Id}",
            thing.Id,
            await PapersAsync(publisher.Person, kind == Home ? "TitleDeed" : "ProofOfOwnership"));
        await DecideAsync(own, Approve);

        (await ShownAsync(stranger, thing)).Should().Be(Unverified(kind));

        await DecideAsync(await AskAsync(publisher), Approve);
        await DecideAsync(own, Withdraw);

        (await ShownAsync(stranger, thing)).Should().Be(Verified(kind));
    }

    /// <summary>
    /// One member can run two companies. No employer can be checked yet, so what Jobs will announce is said here for it.
    /// </summary>
    [Fact]
    public async Task A_check_on_one_employer_says_nothing_about_another_of_the_same_member()
    {
        var stranger = await MemberAsync();
        var (member, one, other) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (first, second) = (new Thing("jobs", "GW", Guid.NewGuid()), new Thing("jobs", "GW", Guid.NewGuid()));

        await HearAsync(JobPublished(first, one, member));
        await HearAsync(JobPublished(second, other, member));
        await HearAsync(EmployerDecided(one, member, isVerified: true));

        (await ShownAsync(stranger, first)).Should().Be(new Shown(true, 0.7m));
        (await ShownAsync(stranger, second)).Should().Be(new Shown(false, 0.4m));

        await HearAsync(EmployerDecided(one, member, isVerified: false));

        (await ShownAsync(stranger, first)).Should().Be(new Shown(false, 0.4m));
    }

    // ── When it ends ────────────────────────────────────────────────────────────────────────

    /// <summary>Nobody withdraws the check here, and it stops counting all the same.</summary>
    [Theory]
    [InlineData("it ran out", "MC")]
    [InlineData("the shop became a person", "LI")]
    public async Task A_check_that_ends_in_another_way_takes_the_badge_with_it(string how, string country)
    {
        var stranger = await MemberAsync();
        var shop = await PublisherAsync(Listing, country);
        var item = await PublishedAsync(shop);
        var check = await AskAsync(shop);
        await DecideAsync(check, Approve);

        (await ShownAsync(stranger, item)).Should().Be(Verified(Listing));

        if (how == "it ran out")
        {
            await LapseAsync(check);
        }
        else
        {
            await SucceededAsync(await shop.Person.Client.PutAsJsonAsync(
                $"{MarketplaceRoot}/sellers/me",
                new { displayName = "Amara Obi", kind = "Individual", countryCode = country },
                JsonOptions));
        }

        (await ShownAsync(stranger, item)).Should().Be(Unverified(Listing));
    }

    /// <summary>
    /// A page of suggestions is used again for half an hour, each with the sentence that was written for it. The reader
    /// lives somewhere else, or it would say so instead.
    /// </summary>
    [Fact]
    public async Task A_page_that_is_used_again_does_not_say_that_an_ended_check_stands()
    {
        var stranger = await MemberAsync();
        var landlord = await PublisherAsync(Home, "TL");
        var home = await PublishedAsync(landlord);
        var check = await AskAsync(landlord);
        await DecideAsync(check, Approve);

        (await SeenAsync(stranger, home))!.Reason!.Text.Should().Be("Verified by Diaspora.");

        await DecideAsync(check, Withdraw);

        var seen = (await SeenAsync(stranger, home))!;
        seen.IsVerified.Should().BeFalse();
        seen.Reason!.Text.Should().NotBeNullOrEmpty().And.NotContain("Verified");
    }

    // ── What a new badge is not ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Newer things go first, and nothing is newer for what became of a check. What was taken down stays down, and is
    /// not even touched, because it is deleted 60 days after its last change. It has the badge when it comes back.
    /// </summary>
    [Fact]
    public async Task A_new_badge_is_no_news_and_brings_nothing_back()
    {
        var stranger = await MemberAsync();
        var shop = await PublisherAsync(Listing, "SO");
        var offered = await PublishedAsync(shop);
        var archived = await PublishedAsync(shop);
        await SucceededAsync(await shop.Person.Client.PostAsJsonAsync(
            $"{MarketplaceRoot}/listings/{archived.Id}/archive", new { }, JsonOptions));

        (await SuggestedAsync(stranger, archived)).Should().BeNull();
        var (before, hidden) = (await EntryAsync(offered), await EntryAsync(archived));
        var said = await MessagesAboutAsync(offered);

        await DecideAsync(await AskAsync(shop), Approve);

        (await ShownAsync(stranger, offered)).Should().Be(Verified(Listing));
        (await EntryAsync(offered)).Should().BeEquivalentTo(new { before.PublishedAt, before.SourceUpdatedAt });
        (await MessagesAboutAsync(offered)).Should().Be(said, "nobody hears of the listing again");

        (await SuggestedAsync(stranger, archived)).Should().BeNull();
        (await EntryAsync(archived)).Should().BeEquivalentTo(new { IsActive = false, hidden.ModifiedAt });

        foreach (var step in new[] { "restore", "publish" })
        {
            await SucceededAsync(await shop.Person.Client.PostAsJsonAsync(
                $"{MarketplaceRoot}/listings/{archived.Id}/{step}", new { visibility = "Public" }, JsonOptions));
        }

        (await ShownAsync(stranger, archived)).Should().Be(Verified(Listing));
    }

    // ── Messages out of turn ────────────────────────────────────────────────────────────────

    /// <summary>
    /// What is said of a landlord arrives in order, and so does what is said of a home. Nothing keeps the one in order
    /// with the other, and a message that failed is tried again after newer ones.
    /// </summary>
    [Fact]
    public async Task A_message_that_arrives_late_does_not_undo_a_newer_one()
    {
        var now = DateTimeOffset.UtcNow;
        var (landlord, another) = (Guid.NewGuid(), Guid.NewGuid());
        var (home, elsewhere) = (SomeHome(), SomeHome());

        await HearAsync(LandlordDecided(landlord, isVerified: false, now));
        await HearAsync(HomePublished(home, landlord, isVerified: true, now.AddMinutes(-5)));

        await HearAsync(HomePublished(elsewhere, another, isVerified: true, now));
        await HearAsync(LandlordDecided(another, isVerified: false, now.AddMinutes(-5)));

        (await EntryAsync(home)).Should().BeEquivalentTo(
            new { IsVerified = false, QualityScore = 0.3m }, "the check was withdrawn after this was published");
        (await EntryAsync(elsewhere)).Should().BeEquivalentTo(
            new { IsVerified = true, QualityScore = 0.8m }, "the landlord was verified again before this was published");
    }

    /// <summary>
    /// A request reads the check when it begins, and writes its message when it ends. What is decided in between has
    /// the older message and is the newer answer: for what is being published, and for all that was there already.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task What_is_decided_while_something_is_being_published_counts(bool isApproved, bool arrivesFirst)
    {
        var now = DateTimeOffset.UtcNow;
        var landlord = Guid.NewGuid();
        var (before, meanwhile) = (SomeHome(), SomeHome());
        var decided = LandlordDecided(landlord, isApproved, now.AddSeconds(-5));
        var published = HomePublished(meanwhile, landlord, isVerified: !isApproved, now);

        await HearAsync(HomePublished(before, landlord, isVerified: !isApproved, now.AddHours(-1)));
        await HearAsync(arrivesFirst ? decided : published);
        await HearAsync(arrivesFirst ? published : decided);

        foreach (var home in new[] { before, meanwhile })
        {
            (await EntryAsync(home)).Should().BeEquivalentTo(
                new { IsVerified = isApproved, QualityScore = isApproved ? 0.8m : 0.3m });
        }
    }

    /// <summary>
    /// Whether a check stands is remembered for each publisher, for messages like those above. Not for ever: it goes
    /// 60 days after the last of them, unless something of theirs is still here or could still come back.
    /// </summary>
    [Fact]
    public async Task What_was_said_of_a_check_is_forgotten_when_there_is_nothing_left_to_say_it_of()
    {
        var now = DateTimeOffset.UtcNow;
        var (gone, recent, archived) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var home = HomePublished(SomeHome(), archived, isVerified: true, now.AddDays(-61));

        await HearAsync(LandlordDecided(gone, isVerified: true, now.AddDays(-61)));
        await HearAsync(LandlordDecided(recent, isVerified: true, now.AddDays(-59)));
        await HearAsync(home);
        await HearAsync(home with { EventId = Guid.NewGuid(), IsListedPublicly = false });

        await Factory.Services.GetServices<IHostedService>().OfType<CandidatePruningSweep>().Single().RunOnceAsync();

        (await Factory.ReadAsync(db => db.Set<PublisherBadge>().Select(badge => badge.PublisherId).ToListAsync()))
            .Should().Contain([recent, archived]).And.NotContain(gone);
    }

    // ── Publishing and asking ───────────────────────────────────────────────────────────────

    /// <summary>A landlord, a shop or an organisation, and the member who runs it.</summary>
    private sealed record Publisher(string Kind, string Country, Person Person, Guid Id);

    /// <summary>Something that is suggested, and where: <c>/api/v1/recommendations/{Shelf}</c>.</summary>
    private sealed record Thing(string Shelf, string Country, Guid Id);

    /// <summary>What a suggestion says of whoever published it, and how good that makes it.</summary>
    private sealed record Shown(bool IsVerified, decimal Quality);

    private static Shown Verified(string kind) => new(true, kind == Home ? 0.8m : 0.7m);

    private static Shown Unverified(string kind) => new(false, kind switch { Home => 0.3m, Listing => 0.35m, _ => 0.4m });

    private async Task<Publisher> PublisherAsync(string kind, string country)
    {
        var person = await MemberAsync();

        var id = kind switch
        {
            Home => await MakeAsync(
                person,
                $"{HousingRoot}/landlords",
                "id",
                new { displayName = "Harbour Lettings", kind = "EstateAgent", countryCode = country }),
            Listing => await MakeAsync(
                person,
                $"{MarketplaceRoot}/sellers",
                "sellerId",
                new { displayName = "Harbour Cycles", kind = "Business", countryCode = country }),
            _ => await PublishAsync(
                person,
                $"{CommunityLifeRoot}/organizations",
                "organizationId",
                new
                {
                    name = $"Harbour Association {Guid.NewGuid():N}",
                    summary = "A body for everybody.",
                    organizationTypeKey = "cultural-association",
                    countryCode = country,
                    cityName = "Harbour Town"
                })
        };

        return new Publisher(kind, country, person, id);
    }

    /// <param name="publisher">Who publishes it.</param>
    /// <param name="alone">An event that the member holds themselves, without their organisation.</param>
    private static async Task<Thing> PublishedAsync(Publisher publisher, bool alone = false)
    {
        var (person, country) = (publisher.Person, publisher.Country);
        var title = $"Test {Guid.NewGuid():N}";
        var startsAt = DateTimeOffset.UtcNow.AddDays(14);

        return publisher.Kind switch
        {
            Home => new Thing("housing", country, await PublishAsync(
                person,
                $"{HousingRoot}/listings",
                "id",
                new
                {
                    title,
                    summary = "Two bright rooms.",
                    accommodationTypeKey = "apartment",
                    rentAmount = 900,
                    currencyCode = "USD",
                    rentPeriod = "PerMonth",
                    bedrooms = 1,
                    bathrooms = 1,
                    countryCode = country,
                    media = new[] { new { mediaId = Guid.NewGuid(), role = "Cover" } }
                })),
            Listing => new Thing("marketplace", country, await PublishAsync(
                person,
                $"{MarketplaceRoot}/listings",
                "listingId",
                new
                {
                    title,
                    description = "One owner, recently serviced.",
                    categoryKey = "bicycles",
                    listingType = "FixedPrice",
                    condition = "Good",
                    price = 90,
                    currency = "USD",
                    countryCode = country,
                    offersPickup = true,
                    mediaIds = new[] { Guid.NewGuid() }
                })),
            _ => new Thing("events", country, await PublishAsync(
                person,
                $"{CommunityLifeRoot}/events",
                "eventId",
                new
                {
                    title,
                    summary = "An evening for everybody.",
                    categoryKey = "community-meeting",
                    organizationId = alone ? (Guid?)null : publisher.Id,
                    startsAt,
                    endsAt = startsAt.AddHours(3),
                    countryCode = country,
                    cityName = "Harbour Town",
                    venue = new { name = "Community Hall", addressLine1 = "1 High Street" }
                }))
        };
    }

    private static async Task<Guid> PublishAsync(Person person, string route, string idField, object details)
    {
        var id = await MakeAsync(person, route, idField, details);

        await SucceededAsync(await person.Client.PostAsJsonAsync(
            $"{route}/{id}/publish", new { visibility = "Public" }, JsonOptions));

        return id;
    }

    private static async Task<Guid> MakeAsync(Person person, string route, string idField, object details) =>
        (await IdentityApiClient.ReadDataAsync<JsonElement>(
            await person.Client.PostAsJsonAsync(route, details, JsonOptions))).GetProperty(idField).GetGuid();

    /// <summary>Asks for a check on a landlord, a shop or an organisation.</summary>
    private async Task<Guid> AskAsync(Publisher publisher) =>
        await AskAsync(
            publisher.Person,
            publisher.Kind switch
            {
                Home => $"{HousingRoot}/landlords/me",
                Listing => $"{MarketplaceRoot}/sellers/me",
                _ => $"{CommunityLifeRoot}/organizations/{publisher.Id}"
            },
            publisher.Id,
            await EvidenceAsync(publisher.Person));

    /// <summary>Asks for a check on a page, and finds the case that was opened: not every route names it.</summary>
    private async Task<Guid> AskAsync(Person person, string page, Guid subject, object sent)
    {
        await SucceededAsync(await person.Client.PostAsJsonAsync($"{page}/verification", sent, JsonOptions));

        return (await Factory.ReadAsync(db => db.Set<VerificationRequest>().AsNoTracking()
            .SingleAsync(check => check.SubjectId == subject))).Id.Value;
    }

    // ── What other people see of it ─────────────────────────────────────────────────────────

    private async Task<Shown> ShownAsync(Person reader, Thing thing)
    {
        var suggested = await SuggestedAsync(reader, thing);
        suggested.Should().NotBeNull("it is on offer, whoever published it");

        return new Shown(suggested!.IsVerified, (await EntryAsync(thing)).QualityScore);
    }

    /// <summary>The thing as it is suggested in its own country, on a new page, or null.</summary>
    private Task<RecommendationShape?> SuggestedAsync(Person reader, Thing thing) =>
        SuggestedAsync(reader, thing, $"country={thing.Country}&refresh=true");

    /// <summary>The thing as it is suggested where the reader lives, on the page they were shown last.</summary>
    private Task<RecommendationShape?> SeenAsync(Person reader, Thing thing) =>
        SuggestedAsync(reader, thing, "refresh=false");

    private async Task<RecommendationShape?> SuggestedAsync(Person reader, Thing thing, string query)
    {
        await Factory.DrainOutboxAsync();

        var page = await IdentityApiClient.ReadDataAsync<RecommendationPageShape>(
            await reader.Client.GetAsync($"/api/v1/recommendations/{thing.Shelf}?limit=100&{query}"));

        return page.Items.SingleOrDefault(item => item.TargetId == thing.Id);
    }

    /// <summary>What Recommendations holds of it, whether it is shown to people or not.</summary>
    private Task<RecommendationCandidate> EntryAsync(Thing thing) =>
        Factory.ReadAsync(db => db.Set<RecommendationCandidate>().AsNoTracking()
            .SingleAsync(entry => entry.Target.TargetId == thing.Id));

    /// <summary>How many messages have named it. Everything anybody is told of it begins with one.</summary>
    private Task<int> MessagesAboutAsync(Thing thing) =>
        Factory.ReadAsync(db => db.Set<OutboxMessage>().CountAsync(row => row.Payload.Contains(thing.Id.ToString())));

    // ── Messages said by hand ───────────────────────────────────────────────────────────────

    /// <summary>Delivers a message before the next one is sent, so that a test decides what arrives first.</summary>
    private async Task HearAsync(IIntegrationEvent said)
    {
        await Factory.PublishFactsAsync(said);
        await Factory.DrainOutboxAsync();
    }

    /// <summary>A home that only messages speak of.</summary>
    private static Thing SomeHome() => new("housing", "SR", Guid.NewGuid());

    private static HousingPublishedIntegrationEvent HomePublished(
        Thing home, Guid landlord, bool isVerified, DateTimeOffset at) => new()
        {
            OccurredAt = at,
            ListingId = home.Id,
            LandlordId = landlord,
            LandlordName = "Harbour Lettings",
            LandlordKind = "EstateAgent",
            IsLandlordVerified = isVerified,
            Title = $"Test {home.Id:N}",
            Slug = $"test-{home.Id:N}",
            AccommodationTypeKey = "apartment",
            IsRentDisclosed = false,
            Bedrooms = 1,
            Bathrooms = 1,
            FurnishedStatus = "Unfurnished",
            TotalUnits = 1,
            AcceptsShortStay = false,
            AcceptsLongStay = true,
            IsStudentFriendly = false,
            IsFamilyFriendly = false,
            IsSharedAccommodation = false,
            CountryCode = home.Country,
            IsFirstPublication = true,
            PublishedAt = at
        };

    private static LandlordVerifiedIntegrationEvent LandlordDecided(
        Guid landlord, bool isVerified, DateTimeOffset at) => new()
        {
            OccurredAt = at,
            LandlordId = landlord,
            OwnerUserId = Guid.NewGuid(),
            LandlordName = "Harbour Lettings",
            LandlordKind = "EstateAgent",
            PreviousState = isVerified ? "Pending" : "Verified",
            CurrentState = isVerified ? "Verified" : "Revoked",
            IsVerified = isVerified,
            ChangedAt = at
        };

    private static JobPublishedIntegrationEvent JobPublished(Thing job, Guid employer, Guid member) => new()
    {
        JobId = job.Id,
        EmployerId = employer,
        EmployerName = "Harbour Works",
        IsEmployerVerified = false,
        EmployerUserId = member,
        Title = $"Test {job.Id:N}",
        Slug = $"test-{job.Id:N}",
        CategoryKey = "healthcare",
        Tags = [],
        SkillKeys = [],
        CountryCode = job.Country,
        WorkplaceType = "OnSite",
        JobType = "FullTime",
        ExperienceLevel = "Mid",
        OffersVisaSponsorship = false,
        OffersRelocationAssistance = false,
        IsSalaryDisclosed = false,
        VacancyCount = 1,
        IsFirstPublication = true,
        PublishedAt = DateTimeOffset.UtcNow
    };

    private static EmployerVerifiedIntegrationEvent EmployerDecided(Guid employer, Guid member, bool isVerified) => new()
    {
        EmployerId = employer,
        EmployerUserId = member,
        EmployerName = "Harbour Works",
        PreviousState = isVerified ? "Pending" : "Verified",
        CurrentState = isVerified ? "Verified" : "Revoked",
        IsVerified = isVerified,
        ChangedAt = DateTimeOffset.UtcNow
    };
}
