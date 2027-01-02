using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The list of somebody's organizations says what stops an event from being made for each of them.
/// <para>
/// An event is refused for an organization that is not live, whatever the caller's role in it, and every new
/// organization begins as a draft. The list did not say so, and a form that offered all of them learned it from
/// the refusal, after everything had been filled in.
/// </para>
/// <para>
/// A suspended or archived one takes nothing else that is new either (1 Jan 2027): no poll, no volunteer opportunity,
/// no announcement and no fundraiser. What it already has can still be ended.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class MyOrganizationsEventsTests : PooledIdentityTestBase
{
    private const string Mine = "/api/v1/communities/organizations/me";
    private const string CommunityLife = "/api/v1/community-life";
    private const string Communities = "/api/v1/communities";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public MyOrganizationsEventsTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// The list and the route have to agree, so each state is asked of both: what stops an event, and whether
    /// making one is refused.
    /// </summary>
    [Theory]
    [InlineData("draft", "Draft")]
    [InlineData("waiting for review", "Submitted")]
    [InlineData("published", null)]
    [InlineData("hidden by a moderator", "Suspended")]
    [InlineData("suspended", "Suspended")]
    [InlineData("archived", "Archived")]
    public async Task The_list_says_what_making_an_event_would_answer(string state, string? blockedBy)
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, state);

        (await RowAsync(owner, organizationId)).EventsBlockedBy.Should().Be(blockedBy);

        var made = await MakeSeriesAsync(owner, organizationId);
        made.IsSuccessStatusCode.Should().Be(blockedBy is null, await made.Content.ReadAsStringAsync());
    }

    /// <summary>A draft that was taken down cannot be published, so its owner is not told to publish it.</summary>
    [Fact]
    public async Task A_draft_that_was_taken_down_is_stopped_by_that()
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, "draft");
        await ModerateAsync(organizationId, organization => organization.Suspend("Not a real body.", UserId.New(), DateTimeOffset.UtcNow));

        (await RowAsync(owner, organizationId)).EventsBlockedBy.Should().Be("Suspended");
        (await PublishAsync(owner, organizationId)).IsSuccessStatusCode.Should().BeFalse();
    }

    /// <summary>
    /// The page of one that is not live tells an ordinary member that it does not exist, so the list does not
    /// tell them what became of it either. Whoever runs its events is told, because the answer is about them.
    /// </summary>
    [Fact]
    public async Task Only_whoever_runs_its_events_is_told()
    {
        var owner = await PersonAsync();
        var organizer = await PersonAsync();
        var member = await PersonAsync();

        var organizationId = await OrganizationAsync(owner, "published");
        await GiveRoleAsync(owner, organizationId, await JoinAsync(organizer, organizationId), "Organizer");
        await JoinAsync(member, organizationId);

        (await owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/archive", new { }))
            .EnsureSuccessStatusCode();

        (await RowAsync(owner, organizationId)).EventsBlockedBy.Should().Be("Archived");
        (await RowAsync(organizer, organizationId)).EventsBlockedBy.Should().Be("Archived");

        var theirs = await RowAsync(member, organizationId);
        theirs.EventsBlockedBy.Should().BeNull();
        theirs.Capabilities.CanManageEvents.Should().BeFalse("that is why they are not told");
    }

    /// <summary>The refusal names the state it is really in. All of them used to read that it was suspended.</summary>
    [Theory]
    [InlineData("draft", "community-life.organization.not-published")]
    [InlineData("waiting for review", "community-life.organization.not-published")]
    [InlineData("hidden by a moderator", "community-life.organization.suspended")]
    [InlineData("archived", "community-life.organization.archived")]
    public async Task An_event_is_refused_for_what_it_is(string state, string code)
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, state);

        foreach (var make in new[] { MakeSeriesAsync, MakeEventAsync })
        {
            (await CodeAsync(await make(owner, organizationId))).Should().Be(code);
            (await CodeAsync(await make(stranger, organizationId))).Should().Be(
                "community-life.organization.not-member", "why is for the people who run it");
        }
    }

    /// <summary>Everything that is new, for every state an organization can be in. A draft is being put together.</summary>
    [Theory]
    [InlineData("draft", null)]
    [InlineData("published", null)]
    [InlineData("hidden by a moderator", "suspended")]
    [InlineData("suspended", "suspended")]
    [InlineData("archived", "archived")]
    public async Task Nothing_new_is_made_for_one_that_is_away(string state, string? blockedBy)
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, state);

        foreach (var (what, make) in Things)
        {
            var made = await make(owner, organizationId);

            if (blockedBy is null)
            {
                made.IsSuccessStatusCode.Should().BeTrue("{0}: {1}", what, await made.Content.ReadAsStringAsync());
                continue;
            }

            made.StatusCode.Should().Be(HttpStatusCode.Conflict, "{0}", what);
            (await CodeAsync(made)).Should().Be(
                what == "a fundraiser"
                    ? "financial.campaign.organization_closed"
                    : $"communities.organization.{blockedBy}",
                "{0}", what);
        }
    }

    /// <summary>What was drafted before it went away is not published while it is, and what runs can be ended.</summary>
    [Fact]
    public async Task What_it_has_can_be_ended_and_not_started()
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, "published");
        var (poll, openPoll) = (await PollAsync(publish: false), await PollAsync(publish: true));
        var (shift, openShift) = (await OpportunityAsync(publish: false), await OpportunityAsync(publish: true));
        var (fundraiser, openFundraiser) = (await IdAsync("campaignId", MakeFundraiserAsync), await IdAsync("campaignId", MakeFundraiserAsync));
        var waiting = await IdAsync("campaignId", MakeFundraiserAsync);
        await DoneAsync($"campaigns/{openFundraiser}/submit");
        await DoneAsync($"campaigns/{openFundraiser}/publish");
        await DoneAsync($"campaigns/{waiting}/submit");

        (await owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/archive", new { }))
            .EnsureSuccessStatusCode();

        await RefusedAsync($"polls/{poll}/publish");
        await RefusedAsync($"volunteer/opportunities/{shift}/publish");
        await RefusedAsync($"campaigns/{fundraiser}/submit");
        await RefusedAsync($"campaigns/{waiting}/publish");

        await DoneAsync($"polls/{openPoll}/close");
        await DoneAsync($"polls/{openPoll}/publish-results");
        await DoneAsync($"polls/{poll}/cancel");
        await DoneAsync($"volunteer/opportunities/{openShift}/close");
        await DoneAsync($"volunteer/opportunities/{shift}/cancel");
        await DoneAsync($"campaigns/{openFundraiser}/pause");
        await RefusedAsync($"campaigns/{openFundraiser}/resume");
        await DoneAsync($"campaigns/{openFundraiser}/close");
        await DoneAsync($"campaigns/{fundraiser}/cancel");

        (await owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/restore", new { }))
            .EnsureSuccessStatusCode();

        (await MakePollAsync(owner, organizationId)).IsSuccessStatusCode.Should().BeTrue("it is back");

        Task<Guid> PollAsync(bool publish) =>
            IdAsync("pollId", (person, id) => MakePollAsync(person, id, publish));
        Task<Guid> OpportunityAsync(bool publish) =>
            IdAsync("opportunityId", (person, id) => MakeOpportunityAsync(person, id, publish));
        async Task<Guid> IdAsync(string name, Func<HttpClient, Guid, Task<HttpResponseMessage>> make) =>
            (await ReadDataAsync<JsonElement>(await make(owner, organizationId))).GetProperty(name).GetGuid();
        async Task DoneAsync(string path)
        {
            var done = await owner.PostAsJsonAsync($"{Communities}/{path}", new { });
            done.IsSuccessStatusCode.Should().BeTrue("{0}: {1}", path, await done.Content.ReadAsStringAsync());
        }
        async Task RefusedAsync(string path) =>
            (await owner.PostAsJsonAsync($"{Communities}/{path}", new { })).StatusCode
            .Should().Be(HttpStatusCode.Conflict, path);
    }

    /// <summary>Somebody who may not make a poll hears that, and not what became of the organization.</summary>
    [Fact]
    public async Task Whoever_may_make_none_of_it_hears_only_that()
    {
        var owner = await PersonAsync();
        var moderator = await PersonAsync();
        var member = await PersonAsync();

        var organizationId = await OrganizationAsync(owner, "published");
        await GiveRoleAsync(owner, organizationId, await JoinAsync(moderator, organizationId), "Moderator");
        await JoinAsync(member, organizationId);
        (await owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/archive", new { }))
            .EnsureSuccessStatusCode();

        (await MakePollAsync(member, organizationId)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // A moderator makes polls and no events, and learns beforehand why there can be none.
        (await MakePollAsync(moderator, organizationId)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await RowAsync(moderator, organizationId)).EventsBlockedBy.Should().Be("Archived");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static readonly (string What, Func<HttpClient, Guid, Task<HttpResponseMessage>> Make)[] Things =
    [
        ("a poll", (person, id) => MakePollAsync(person, id)),
        ("a volunteer opportunity", (person, id) => MakeOpportunityAsync(person, id)),
        ("an announcement", MakeAnnouncementAsync),
        ("a fundraiser", MakeFundraiserAsync)
    ];

    private static Task<HttpResponseMessage> MakePollAsync(HttpClient person, Guid organizationId, bool publish = true) =>
        person.PostAsJsonAsync($"{Communities}/polls", new
        {
            question = "Should we move the meeting?",
            votingType = "SingleChoice",
            audience = "OrganizationMembers",
            organizationId,
            options = new[] { new { label = "Yes" }, new { label = "No" } },
            showResultsBeforeClose = true,
            publish
        });

    private static Task<HttpResponseMessage> MakeOpportunityAsync(
        HttpClient person, Guid organizationId, bool publish = true) =>
        person.PostAsJsonAsync($"{Communities}/volunteer/opportunities", new
        {
            organizationId,
            title = "Foodbank stewards",
            description = "Help us run the foodbank.",
            cause = "Food poverty",
            countryCode = "GB",
            cityName = "London",
            startsAt = DateTimeOffset.UtcNow.AddDays(14),
            endsAt = DateTimeOffset.UtcNow.AddDays(14).AddHours(4),
            publish
        });

    private static Task<HttpResponseMessage> MakeAnnouncementAsync(HttpClient person, Guid organizationId) =>
        person.PostAsJsonAsync($"{Communities}/announcements", new
        {
            scope = "Organization",
            scopeId = organizationId,
            title = "Annual general meeting",
            body = "Saturday, in the hall."
        });

    private static Task<HttpResponseMessage> MakeFundraiserAsync(HttpClient person, Guid organizationId) =>
        person.PostAsJsonAsync($"{Communities}/campaigns", new
        {
            title = "A roof before the rains",
            summary = "The storm took it.",
            story = "The whole story, at length.",
            category = "Emergency",
            targetAmount = 100m,
            currency = "GBP",
            deadline = DateTimeOffset.UtcNow.AddDays(90),
            beneficiaryType = "Member",
            beneficiaryName = "Kofi Boateng",
            organizationId,
            countryCode = "GB",
            acceptedTerms = true
        });

    private static Task<HttpResponseMessage> MakeEventAsync(HttpClient person, Guid organizationId) =>
        person.PostAsJsonAsync($"{CommunityLife}/events", new
        {
            title = $"Gathering {Guid.NewGuid():N}",
            summary = "A gathering for the list of organizations.",
            categoryKey = "community-meeting",
            organizationId,
            startsAt = DateTimeOffset.UtcNow.AddDays(14),
            endsAt = DateTimeOffset.UtcNow.AddDays(14).AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" }
        });

    private static async Task<string?> CodeAsync(HttpResponseMessage refused)
    {
        var body = await refused.Content.ReadAsStringAsync();
        refused.IsSuccessStatusCode.Should().BeFalse(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("code").GetString();
    }

    private async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    private async Task<Guid> OrganizationAsync(HttpClient owner, string state)
    {
        var created = await ReadDataAsync<OrganizationDto>(
            await owner.PostAsJsonAsync(
                $"{CommunityLife}/organizations",
                new
                {
                    name = $"Association of the Events List {Guid.NewGuid():N}",
                    summary = "A body for the list of organizations.",
                    organizationTypeKey = "cultural-association",
                    countryCode = "GB",
                    cityName = "London",
                    membershipPolicy = "Open"
                }));
        var organizationId = created.OrganizationId;

        if (state == "draft")
        {
            return organizationId;
        }

        (await PublishAsync(owner, organizationId, submitForReview: state == "waiting for review"))
            .EnsureSuccessStatusCode();

        var moderator = UserId.New();
        var now = DateTimeOffset.UtcNow;

        switch (state)
        {
            case "hidden by a moderator":
                await ModerateAsync(organizationId, organization => organization.Hide("Is this real?", moderator, now));
                break;

            case "suspended":
                await ModerateAsync(organizationId, organization => organization.Suspend("Asks for fees.", moderator, now));
                break;

            case "archived":
                (await owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/archive", new { }))
                    .EnsureSuccessStatusCode();
                break;
        }

        return organizationId;
    }

    private static Task<HttpResponseMessage> PublishAsync(
        HttpClient owner, Guid organizationId, bool submitForReview = false) =>
        owner.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/publish", new { submitForReview });

    private async Task ModerateAsync(Guid organizationId, Action<Organization> decide)
    {
        using var scope = Factory.Services.CreateScope();
        var id = OrganizationId.From(organizationId);

        decide(await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Organization>().SingleAsync(organization => organization.Id == id));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<Guid> JoinAsync(HttpClient person, Guid organizationId) =>
        (await ReadDataAsync<MembershipDto>(
            await person.PostAsJsonAsync($"{CommunityLife}/organizations/{organizationId}/members", new { })))
        .MembershipId;

    private static async Task GiveRoleAsync(HttpClient owner, Guid organizationId, Guid membershipId, string role) =>
        (await owner.PutAsJsonAsync(
            $"{CommunityLife}/organizations/{organizationId}/members/{membershipId}/role", new { role }))
        .EnsureSuccessStatusCode();

    private static async Task<MyOrganizationDto> RowAsync(HttpClient person, Guid organizationId) =>
        (await ReadDataAsync<List<MyOrganizationDto>>(await person.GetAsync(Mine)))
        .Should().ContainSingle(row => row.OrganizationId == organizationId).Subject;

    private static Task<HttpResponseMessage> MakeSeriesAsync(HttpClient person, Guid organizationId) =>
        person.PostAsJsonAsync(
            $"{CommunityLife}/events/series",
            new
            {
                title = $"Weekly meetup {Guid.NewGuid():N}",
                summary = "A gathering for the list of organizations.",
                categoryKey = "community-meeting",
                organizationId,
                startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7))
                    .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                startTime = "19:00:00",
                durationMinutes = 120,
                timeZoneId = "Europe/London",
                recurrence = new { frequency = "Weekly", interval = 1 },
                countryCode = "GB",
                cityName = "London",
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" }
            });

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue("the body says why it was not: {0}", body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Deserialize<T>(JsonOptions)!;
    }

    private sealed record OrganizationDto(Guid OrganizationId);

    private sealed record MembershipDto(Guid MembershipId);

    private sealed record CapabilitiesDto(bool CanManageEvents);

    private sealed record MyOrganizationDto(
        Guid OrganizationId, string? EventsBlockedBy, CapabilitiesDto Capabilities);
}
