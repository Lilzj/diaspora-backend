using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Neighborhoods;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A landlord who asks for their account to be deleted is told it is hidden straight away. Their page and their
/// homes go with the account thirty days later, so nobody finds them from the moment they ask (23 Dec 2026).
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/housing";

    private static readonly TestStreet Street = new(-4.6203, 55.4550);

    public HousingHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task What_a_landlord_put_up_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var landlord = await MemberAsync();
        var tenant = await MemberAsync();
        var guest = Factory.CreateClient();

        var page = await LandlordAsync(landlord);
        await ReviewAsync(tenant, landlord, page, await LetAsync(landlord, "A flat let last year"));

        var inTheCountry = await InTheCountryAsync(tenant.Client);

        var words = Words("veranda");
        var home = await LetAsync(landlord, words);
        var said = await SayAboutTheStreetAsync(landlord);

        var pageAddress = await SlugAsync(guest, $"{Root}/landlords/{page}");
        var homeAddress = await SlugAsync(guest, $"{Root}/listings/{home}");

        await HiddenWhileWaitingAsync(landlord, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(guest, $"{Root}/search?query={words}", home),
            ["the number the search found"] = async () =>
                (await GetAsync(guest, $"{Root}/search?query={words}")).GetProperty("totalCount").GetInt32(),
            ["the search for one landlord"] = Lists(guest, $"{Root}/search?landlordId={page}", home),
            ["the search around a point"] = Lists(guest, $"{Root}/search?{Street.Near}", home),
            ["the search as a member"] = Lists(tenant.Client, $"{Root}/search?query={words}", home),
            ["the map"] = Lists(tenant.Client, $"/api/v1/location/nearby?{Street.Near}&resourceTypes=housing", home),
            ["the number in the country"] = Above(inTheCountry, () => InTheCountryAsync(tenant.Client)),
            ["the home"] = Opens(guest, $"{Root}/listings/{home}"),
            ["the home by its address"] = Opens(guest, $"{Root}/listings/{homeAddress}"),
            ["the landlord"] = Opens(guest, $"{Root}/landlords/{page}"),
            ["the landlord by their address"] = Opens(guest, $"{Root}/landlords/{pageAddress}"),
            ["what tenants wrote about the landlord"] = Opens(guest, $"{Root}/landlords/{page}/reviews"),
            ["what they said about the street"] = Lists(guest, $"{Root}/area/insights?{Street.Near}", said)
        });
    }

    /// <summary>A neighbourhood that says it has one home shows one home.</summary>
    [Fact]
    public async Task A_neighbourhood_counts_what_can_be_found_there()
    {
        var landlord = await MemberAsync();
        var guest = Factory.CreateClient();

        await LandlordAsync(landlord);

        var name = Words("Quarter ");
        var area = await NeighbourhoodAsync(name);
        await LetAsync(landlord, "A flat in a quarter", area);

        await HiddenWhileWaitingAsync(landlord, new Dictionary<string, Func<Task<int>>>
        {
            ["the list of neighbourhoods"] = async () =>
                (await GetAsync(guest, $"{Root}/neighborhoods?query={Uri.EscapeDataString(name)}"))
                .EnumerateArray().Single(row => row.GetProperty("areaId").GetGuid() == area)
                .GetProperty("listingCount").GetInt32(),
            ["the neighbourhood"] = async () =>
                (await GetAsync(guest, $"{Root}/neighborhoods/{area}"))
                .GetProperty("statistics").GetProperty("listingCount").GetInt32()
        });
    }

    /// <summary>
    /// Somebody else letting a home in the same quarter makes it count again. The landlord who waits has to be in
    /// that count too, or signing in would bring back a home that the quarter never counts.
    /// </summary>
    [Fact]
    public async Task What_a_neighbourhood_stores_does_not_forget_who_is_waiting()
    {
        var landlord = await MemberAsync();
        var neighbour = await MemberAsync();
        var guest = Factory.CreateClient();

        await LandlordAsync(landlord);
        await LandlordAsync(neighbour);

        var name = Words("Quarter ");
        var area = await NeighbourhoodAsync(name);
        await LetAsync(landlord, "A flat that waits", area);

        await AskToBeDeletedAsync(landlord);
        await LetAsync(neighbour, "A flat next door", area);

        async Task<int> ShownAsync() =>
            (await GetAsync(guest, $"{Root}/neighborhoods?query={Uri.EscapeDataString(name)}"))
            .EnumerateArray().Single().GetProperty("listingCount").GetInt32();

        (await ShownAsync()).Should().Be(1);
        (await Factory.ReadAsync(db => db.Set<NeighborhoodProfile>().AsNoTracking()
                .Where(profile => profile.AreaId == area).Select(profile => profile.ListingCount).SingleAsync()))
            .Should().Be(2, "nobody counts again when somebody signs in");

        await SignInAgainAsync(landlord);

        (await ShownAsync()).Should().Be(2);
    }

    /// <summary>A viewing they agreed is in the seeker's diary too.</summary>
    [Fact]
    public async Task Somebody_who_asked_to_view_or_rent_it_still_opens_the_home()
    {
        var landlord = await MemberAsync();
        var viewing = await MemberAsync();
        var renting = await MemberAsync();
        var passing = await MemberAsync();

        await LandlordAsync(landlord);
        var home = await LetAsync(landlord, "A flat with a visitor", units: 2);

        var visit = (await PostAsync(viewing, $"{Root}/listings/{home}/viewings", new
        {
            preferredAt = DateTimeOffset.UtcNow.AddDays(3)
        })).GetProperty("id").GetGuid();
        var request = await AskForAsync(renting, home);

        await AskToBeDeletedAsync(landlord);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the home, for who is to view it"] = Opens(viewing.Client, $"{Root}/listings/{home}"),
            ["the home, for who asked to rent it"] = Opens(renting.Client, $"{Root}/listings/{home}"),
            ["the viewing"] = Opens(viewing.Client, $"{Root}/viewings/{visit}"),
            ["their diary"] = Lists(viewing.Client, $"{Root}/viewings?side=member", visit),
            ["the request"] = Opens(renting.Client, $"{Root}/reservations/{request}"),
            ["their list of requests"] = Lists(renting.Client, $"{Root}/reservations?side=member", request)
        }, 1)).Should().BeEmpty("it is on their own record");

        (await Opens(passing.Client, $"{Root}/listings/{home}")()).Should().Be(0);

        // Reading it is all that is left: nothing new is begun with somebody who will not answer.
        await RefusesAsForNothingAsync(
            passing.Client,
            HttpMethod.Post,
            Root + "/listings/{0}/viewings",
            home,
            new { preferredAt = DateTimeOffset.UtcNow.AddDays(4) });
    }

    [Fact]
    public async Task Staff_still_open_the_home_and_the_landlord()
    {
        var landlord = await MemberAsync();
        var staff = await StaffAsync();

        var page = await LandlordAsync(landlord);
        var home = await LetAsync(landlord, "A flat under review");

        await AskToBeDeletedAsync(landlord);

        (await Opens(staff.Client, $"{Root}/listings/{home}")()).Should().Be(1);
        (await Opens(staff.Client, $"{Root}/landlords/{page}")()).Should().Be(1);
    }

    /// <summary>A link that says more than "not found" would tell a stranger that somebody is leaving.</summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var landlord = await MemberAsync();
        var member = await MemberAsync();
        var guest = Factory.CreateClient();

        var page = await LandlordAsync(landlord);
        var home = await LetAsync(landlord, "A flat with a link");

        await AskToBeDeletedAsync(landlord);

        await AnswersAsForNothingAsync(guest, Root + "/listings/{0}", home);
        await AnswersAsForNothingAsync(guest, Root + "/landlords/{0}", page);
        await AnswersAsForNothingAsync(guest, Root + "/landlords/{0}/reviews", page);
        await RefusesAsForNothingAsync(
            member.Client,
            HttpMethod.Post,
            Root + "/landlords/{0}/reviews",
            page,
            new { reservationId = Guid.NewGuid(), rating = 4 });
    }

    // ── Making things ────────────────────────────────────────────────────────────────────────

    private static Task<Guid> LandlordAsync(WaitingTestMember member) =>
        LandlordAsync(member, $"Bel Ombre Rooms {member.Id:N}"[..24]);

    private async Task<Guid> LetAsync(
        WaitingTestMember landlord, string title, Guid? neighbourhood = null, int units = 1)
    {
        var home = await HomeAsync(landlord, title, Street, units);

        if (neighbourhood is { } area)
        {
            // Homes are filed by their point now. Those filed in a quarter before that still are.
            await InDatabaseAsync(async db =>
            {
                var listing = await db.Set<HousingListing>().SingleAsync(row => row.Id == HousingListingId.From(home));

                db.Entry(listing).Reference(row => row.Location).TargetEntry!
                    .Property(location => location!.NeighborhoodAreaId).CurrentValue = area;
            });
        }

        await PostAsync(landlord, $"{Root}/listings/{home}/publish");

        return home;
    }

    private async Task<Guid> NeighbourhoodAsync(string name)
    {
        var area = Guid.NewGuid();

        await InDatabaseAsync(db =>
        {
            var profile = NeighborhoodProfile.Create(
                NeighborhoodProfileId.New(), area, "SC", name, $"quarter-{area:N}", DateTimeOffset.UtcNow).Value;

            profile.Approve(UserId.New(), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();

            db.Set<NeighborhoodProfile>().Add(profile);

            return Task.CompletedTask;
        });

        return area;
    }

    /// <summary>What a member says about a street, once a moderator has let it through.</summary>
    private async Task<Guid> SayAboutTheStreetAsync(WaitingTestMember member)
    {
        var said = (await PostAsync(member, $"{Root}/area/insights", new
        {
            latitude = Street.Latitude,
            longitude = Street.Longitude,
            placeName = "Bel Air",
            countryCode = "SC",
            category = "Transport",
            body = "The last bus up the hill leaves at seven."
        })).GetProperty("id").GetGuid();

        await InDatabaseAsync(async db =>
            (await db.Set<NeighborhoodInsight>().SingleAsync(row => row.Id == NeighborhoodInsightId.From(said)))
            .Approve(UserId.New(), null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        return said;
    }

    private static async Task<Guid> AskForAsync(WaitingTestMember seeker, Guid home) =>
        (await PostAsync(seeker, $"{Root}/listings/{home}/reservations", new
        {
            units = 1,
            occupants = 1,
            moveInDate = DateTimeOffset.UtcNow.AddDays(20),
            agreedRent = 400m,
            currencyCode = "USD",
            rentPeriod = "PerMonth"
        })).GetProperty("id").GetGuid();

    private static async Task ReviewAsync(
        WaitingTestMember tenant, WaitingTestMember landlord, Guid page, Guid home)
    {
        var tenancy = await AskForAsync(tenant, home);

        foreach (var action in (string[])["Accept", "LeaseSigned", "Occupy"])
        {
            await PostAsync(landlord, $"{Root}/reservations/{tenancy}", new { action });
        }

        await PostAsync(tenant, $"{Root}/landlords/{page}/reviews", new
        {
            reservationId = tenancy,
            rating = 5,
            body = "Answers the same day, and the roof does not leak."
        });
    }

    private async Task InDatabaseAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        await change(db);
        await db.SaveChangesAsync();
    }

    private static Task<int> InTheCountryAsync(HttpClient reader) => InCountryAsync(reader, "SC", "housing");
}
