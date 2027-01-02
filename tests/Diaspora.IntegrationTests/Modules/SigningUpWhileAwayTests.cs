using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// While an organization is suspended, archived or deleted, nobody signs up for its events or applies for its
/// membership (owner, 2 Jan 2027). The page and the request give the same reason, and neither says what became of it.
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class SigningUpWhileAwayTests : OrganizationAwayTestBase
{
    private const string Events = "/api/v1/community-life/events";
    private const string Communities = "/api/v1/communities";
    private const string NoSignUps = "community-life.organization.not-active";
    private const string NoMembers = "communities.organization.not-active";

    private const string WhyNoSignUps =
        "This organization is not active at the moment, so nobody can sign up for its events.";

    private const string WhyNoMembers =
        "This organization is not active at the moment, so nobody can apply for its membership.";

    public SigningUpWhileAwayTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("hidden")]
    [InlineData("suspended")]
    [InlineData("archived")]
    [InlineData("deleted")]
    public async Task Nobody_signs_up_while_it_is_away_and_it_starts_again_with_it(string how)
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var single = await EventAsync(owner, organization);
        var (series, date) = await SeriesAsync(owner, organization);

        var bringBack = await TakeAwayAsync(owner, organization, how);

        await ShouldSayAsync(WhyNoSignUps);

        foreach (var gathering in new[] { single, date })
        {
            await ShouldBeRefusedAsync(await AnswerAsync(member, gathering), NoSignUps);
            await ShouldBeRefusedAsync(await AnswerAsync(member, gathering, status: "Interested"), NoSignUps);
        }

        await bringBack();

        await ShouldSayAsync(null);
        (await EventPageAsync(member, single)).GetProperty("capacity").GetProperty("goingCount").GetInt32().Should().Be(0);
        await DataAsync(await AnswerAsync(member, single));
        await DataAsync(await AnswerAsync(member, date));

        async Task ShouldSayAsync(string? why)
        {
            foreach (var gathering in new[] { single, date })
            {
                var page = await EventPageAsync(member, gathering);
                page.GetProperty("acceptsRsvp").GetBoolean().Should().Be(why is null);
                Said(page, "cannotRsvpReason").Should().Be(why);
            }

            Said(await DataAsync(await member.GetAsync($"{Events}/occurrences/{date}")), "cannotRsvpReason").Should().Be(why);

            var dates = (await DataAsync(await member.GetAsync($"{Events}/series/{series}/occurrences"))).GetProperty("items");
            dates.EnumerateArray().Should().NotBeEmpty().And.OnlyContain(row => Said(row, "cannotRsvpReason") == why);

            var whole = await DataAsync(await member.GetAsync($"{Events}/series/{series}"));
            Said(whole.GetProperty("nextOccurrence"), "cannotRsvpReason").Should().Be(why);

            var found = (await DataAsync(await member.GetAsync($"{Events}/series?organizationId={organization}"))).GetProperty("items");
            Said(found.EnumerateArray().Single().GetProperty("nextOccurrence"), "cannotRsvpReason").Should().Be(why);
        }
    }

    /// <summary>
    /// Whoever is coming keeps the place and can still give it up, and it goes to whoever waits for one. If nobody got
    /// it, the first newcomer would once the organization is back.
    /// </summary>
    [Fact]
    public async Task An_answer_from_before_can_be_withdrawn_and_the_place_goes_to_whoever_waits()
    {
        var (owner, going, waiting) = (await PersonAsync(), await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var gathering = await EventAsync(owner, organization, capacity: 1);
        await DataAsync(await AnswerAsync(going, gathering));
        await DataAsync(await AnswerAsync(waiting, gathering));
        (await AnswerOfAsync(waiting, gathering)).Should().Be("Waitlisted");

        await TakeAwayAsync(owner, organization, "suspended");

        await ShouldBeRefusedAsync(await AnswerAsync(going, gathering, party: 2), NoSignUps);
        (await AnswerOfAsync(going, gathering)).Should().Be("Going");

        await DataAsync(await going.DeleteAsync($"{Events}/{gathering}/rsvp"));

        (await AnswerOfAsync(waiting, gathering)).Should().Be("Going");
        await ShouldBeRefusedAsync(await AnswerAsync(going, gathering), NoSignUps);
    }

    /// <summary>What is over or called off says so itself, whatever became of the organization.</summary>
    [Fact]
    public async Task An_event_that_takes_no_answers_gives_its_own_reason()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var gathering = await EventAsync(owner, organization);
        await DataAsync(await owner.PostAsJsonAsync($"{Events}/{gathering}/cancel", new { reason = "The hall flooded." }));

        await TakeAwayAsync(owner, organization, "archived");

        Said(await EventPageAsync(member, gathering), "cannotRsvpReason").Should().BeNull();
        await ShouldBeRefusedAsync(await AnswerAsync(member, gathering), "community-life.rsvp.closed");
    }

    /// <summary>Somebody's own event belongs to no organization.</summary>
    [Fact]
    public async Task An_event_without_an_organization_takes_answers()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var gathering = await EventAsync(owner, organization: null);

        var page = await EventPageAsync(member, gathering);
        page.GetProperty("acceptsRsvp").GetBoolean().Should().BeTrue();
        Said(page, "cannotRsvpReason").Should().BeNull();
        await DataAsync(await AnswerAsync(member, gathering));
    }

    [Theory]
    [InlineData("hidden", null)]
    [InlineData("suspended", null)]
    [InlineData("archived", 25)]
    public async Task Nobody_applies_for_its_membership_while_it_is_away_and_it_starts_again_with_it(string how, int? price)
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await JoinedAsync(owner, member);
        var tier = await ProgrammeAsync(owner, organization, price: price);

        var bringBack = await TakeAwayAsync(owner, organization, how);

        var page = await ProgrammePageAsync(member, organization);
        Said(page, "cannotApplyReason").Should().Be(WhyNoMembers);
        page.GetProperty("isOpen").GetBoolean().Should().BeTrue("the form of whoever runs it is filled in from this");
        await ShouldBeRefusedAsync(await ApplyAsync(member, organization, tier), NoMembers);
        (await MembershipsAsync(member)).Should().BeEmpty();

        await bringBack();

        Said(await ProgrammePageAsync(member, organization), "cannotApplyReason").Should().BeNull();
        (await DataAsync(await ApplyAsync(member, organization, tier))).GetProperty("status").GetString()
            .Should().Be(price is null ? "Active" : "Approved");
    }

    /// <summary>It is not found at all, as before.</summary>
    [Fact]
    public async Task A_deleted_organization_has_no_programme()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var tier = await ProgrammeAsync(owner, organization);

        await TakeAwayAsync(owner, organization, "deleted");

        (await ApplyAsync(member, organization, tier)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>Whoever applied before still gets an answer, and can end the membership and not come back meanwhile.</summary>
    [Fact]
    public async Task An_application_from_before_is_still_answered()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await JoinedAsync(owner, member);
        var tier = await ProgrammeAsync(owner, organization, requiresApproval: true);
        var key = Guid.NewGuid().ToString();
        var membership = (await DataAsync(await ApplyAsync(member, organization, tier, key))).GetProperty("membershipId").GetGuid();

        await TakeAwayAsync(owner, organization, "archived");

        (await DataAsync(await ApplyAsync(member, organization, tier, key))).GetProperty("membershipId").GetGuid()
            .Should().Be(membership, "sending it again is the same application");
        Said(await ProgrammePageAsync(member, organization), "cannotApplyReason").Should().BeNull("they have applied");

        (await DataAsync(await owner.PostAsJsonAsync(
                $"{Communities}/memberships/{membership}/decision", new { decision = "approve" })))
            .GetProperty("status").GetString().Should().Be("Active");

        await DataAsync(await member.PostAsJsonAsync($"{Communities}/memberships/{membership}/cancel", new { }));
        Said(await ProgrammePageAsync(member, organization), "cannotApplyReason").Should().Be(WhyNoMembers);
        await ShouldBeRefusedAsync(await ApplyAsync(member, organization, tier), NoMembers);
    }

    /// <summary>A programme that is closed says so, and a draft takes its own people before its page is out.</summary>
    [Fact]
    public async Task A_closed_programme_gives_its_own_reason_and_a_draft_takes_members()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var closed = await JoinedAsync(owner, member);
        var closedTier = await ProgrammeAsync(owner, closed, isOpen: false);
        var draft = await OrganizationAsync(owner, publish: false);

        await TakeAwayAsync(owner, closed, "archived");

        Said(await ProgrammePageAsync(member, closed), "cannotApplyReason").Should().BeNull();
        await ShouldBeRefusedAsync(await ApplyAsync(member, closed, closedTier), "communities.membership-programme.closed");

        await DataAsync(await ApplyAsync(owner, draft, await ProgrammeAsync(owner, draft)));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static string? Said(JsonElement row, string name) =>
        row.TryGetProperty(name, out var said) ? said.GetString() : null;

    /// <summary>One that somebody belongs to, so they can still open it once it is archived.</summary>
    private static async Task<Guid> JoinedAsync(HttpClient owner, HttpClient member)
    {
        var organization = await OrganizationAsync(owner);
        await DataAsync(await member.PostAsJsonAsync($"{Organizations}/{organization}/members", new { }));

        return organization;
    }

    private static async Task<JsonElement> EventPageAsync(HttpClient person, Guid gathering) =>
        await DataAsync(await person.GetAsync($"{Events}/{gathering}"));

    private static async Task<string?> AnswerOfAsync(HttpClient person, Guid gathering) =>
        Said(await EventPageAsync(person, gathering), "viewerRsvpStatus");

    private static Task<HttpResponseMessage> AnswerAsync(
        HttpClient person, Guid gathering, string status = "Going", int party = 1) =>
        person.PutAsJsonAsync($"{Events}/{gathering}/rsvp", new { status, partySize = party });

    private static async Task<JsonElement> ProgrammePageAsync(HttpClient person, Guid organization) =>
        await DataAsync(await person.GetAsync($"{Communities}/{organization}/membership"));

    private static async Task<IEnumerable<JsonElement>> MembershipsAsync(HttpClient person) =>
        (await DataAsync(await person.GetAsync($"{Communities}/memberships/me"))).EnumerateArray();

    private static Task<HttpResponseMessage> ApplyAsync(HttpClient person, Guid organization, Guid tier, string? key = null) =>
        person.PostAsJsonAsync(
            $"{Communities}/{organization}/memberships/applications", new { tierId = tier, idempotencyKey = key });

    private static async Task<Guid> EventAsync(HttpClient owner, Guid? organization, int? capacity = null)
    {
        var gathering = (await DataAsync(await owner.PostAsJsonAsync(Events, new
        {
            title = $"Harvest supper {Guid.NewGuid():N}",
            summary = "Food and music.",
            categoryKey = "community-meeting",
            organizationId = organization,
            startsAt = DateTimeOffset.UtcNow.AddDays(14),
            endsAt = DateTimeOffset.UtcNow.AddDays(14).AddHours(3),
            timeZoneId = "Europe/London",
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            capacity
        }))).GetProperty("eventId").GetGuid();

        await DataAsync(await owner.PostAsJsonAsync($"{Events}/{gathering}/publish", new { }));

        return gathering;
    }

    private static async Task<(Guid Series, Guid Date)> SeriesAsync(HttpClient owner, Guid organization)
    {
        var series = (await DataAsync(await owner.PostAsJsonAsync($"{Events}/series", new
        {
            title = $"Choir practice {Guid.NewGuid():N}",
            summary = "Every week.",
            categoryKey = "community-meeting",
            organizationId = organization,
            startDate = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            startTime = "19:00:00",
            durationMinutes = 120,
            timeZoneId = "Europe/London",
            recurrence = new { frequency = "Weekly", interval = 1, endKind = "AfterCount", count = 3 },
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            publish = true
        }))).GetProperty("seriesId").GetGuid();

        var dates = (await DataAsync(await owner.GetAsync($"{Events}/series/{series}/occurrences"))).GetProperty("items");

        return (series, dates[0].GetProperty("occurrenceId").GetGuid());
    }

    /// <summary>A programme with one tier, and that tier.</summary>
    private static async Task<Guid> ProgrammeAsync(
        HttpClient owner, Guid organization, int? price = null, bool isOpen = true, bool requiresApproval = false) =>
        (await DataAsync(await owner.PutAsJsonAsync($"{Communities}/{organization}/membership", new
        {
            summary = "Join us.",
            visibility = "Public",
            isOpen,
            requiresApproval,
            tiers = new[]
            {
                new
                {
                    name = "Friend",
                    description = "A friend of ours.",
                    billingPeriod = "Yearly",
                    priceAmount = price,
                    currency = price is null ? null : "GBP",
                    sortOrder = 0
                }
            }
        }))).GetProperty("tiers")[0].GetProperty("tierId").GetGuid();
}
