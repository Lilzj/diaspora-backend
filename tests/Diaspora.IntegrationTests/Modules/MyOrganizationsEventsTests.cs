using System.Globalization;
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
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class MyOrganizationsEventsTests : PooledIdentityTestBase
{
    private const string Mine = "/api/v1/communities/organizations/me";
    private const string CommunityLife = "/api/v1/community-life";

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

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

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
