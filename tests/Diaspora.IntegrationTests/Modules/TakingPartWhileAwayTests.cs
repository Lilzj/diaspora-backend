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
/// While an organization is suspended, archived or deleted, nobody votes in its polls or applies to help it (owner,
/// 2 Jan 2027). The page, the list and the request give the same reason, and none of them says what became of it.
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class TakingPartWhileAwayTests : PooledIdentityTestBase
{
    private const string Organizations = "/api/v1/community-life/organizations";
    private const string Polls = "/api/v1/communities/polls";
    private const string Work = "/api/v1/communities/volunteer/opportunities";
    private const string Away = "communities.organization.not-active";

    public TakingPartWhileAwayTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("hidden")]
    [InlineData("suspended")]
    [InlineData("archived")]
    [InlineData("deleted")]
    public async Task Nobody_votes_or_applies_while_it_is_away_and_both_start_again_with_it(string how)
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var poll = await PollAsync(owner, organization);
        var work = await WorkAsync(owner, organization);

        var bringBack = await TakeAwayAsync(owner, organization, how);

        await ShouldSayAsync(away: true);
        await ShouldBeRefusedAsync(await VoteAsync(member, poll), Away);
        await ShouldBeRefusedAsync(await ApplyAsync(member, work), Away);

        await bringBack();

        await ShouldSayAsync(away: false);
        (await DataAsync(await member.GetAsync($"{Polls}/{poll}"))).GetProperty("totalResponses").GetInt32().Should().Be(0);
        await DataAsync(await VoteAsync(member, poll));
        await DataAsync(await ApplyAsync(member, work));

        async Task ShouldSayAsync(bool away)
        {
            foreach (var (path, can, why, words) in new[]
            {
                ($"{Polls}/{poll}", "canVote", "cannotVoteReason", "vote in its polls"),
                ($"{Polls}?organizationId={organization}", "canVote", "cannotVoteReason", "vote in its polls"),
                ($"{Work}/{work}", "canApply", "cannotApplyReason", "apply to help it"),
                ($"{Work}?organizationId={organization}", "canApply", "cannotApplyReason", "apply to help it")
            })
            {
                var read = await DataAsync(await member.GetAsync(path));
                var row = read.TryGetProperty("items", out var items) ? items.EnumerateArray().Single() : read;
                var reason = row.TryGetProperty(why, out var said) ? said.GetString() : null;

                row.GetProperty(can).GetBoolean().Should().Be(!away, path);
                reason.Should().Be(
                    away ? $"This organization is not active at the moment, so nobody can {words}." : null, path);
            }
        }
    }

    /// <summary>It counts as it was. Sending it again is the same vote, and another answer is a new one.</summary>
    [Fact]
    public async Task A_vote_from_before_stays_as_it_is()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        await DataAsync(await member.PostAsJsonAsync($"{Organizations}/{organization}/members", new { }));
        var open = await PollAsync(owner, organization, allowsChange: true);
        var final = await PollAsync(owner, organization);
        var key = Guid.NewGuid().ToString();
        await DataAsync(await VoteAsync(member, open, key: key));
        await DataAsync(await VoteAsync(member, final));

        await TakeAwayAsync(owner, organization, "archived");

        await DataAsync(await VoteAsync(member, open, key: key));
        await ShouldBeRefusedAsync(await VoteAsync(member, open, option: 1), Away);
        await ShouldBeRefusedAsync(await VoteAsync(member, final, option: 1), "communities.poll.already-voted");

        var result = await DataAsync(await member.GetAsync($"{Polls}/{open}/results"));
        result.GetProperty("options").EnumerateArray().Select(option => option.GetProperty("count").GetInt32())
            .Should().Equal(1, 0);
    }

    /// <summary>Whoever applied before can still leave, and does not come back while it is away.</summary>
    [Fact]
    public async Task An_application_from_before_can_be_withdrawn_and_not_made_again()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner);
        var work = await WorkAsync(owner, organization);
        var application = (await DataAsync(await ApplyAsync(member, work))).GetProperty("applicationId").GetGuid();

        await TakeAwayAsync(owner, organization, "suspended");

        await ShouldBeRefusedAsync(await ApplyAsync(member, work), "communities.volunteer-application.already-applied");
        await DataAsync(await member.PostAsJsonAsync(
            $"/api/v1/communities/volunteer/applications/{application}/withdraw", new { }));
        await ShouldBeRefusedAsync(await ApplyAsync(member, work), Away);
    }

    /// <summary>A draft has its first members before its page is out.</summary>
    [Fact]
    public async Task One_that_is_being_put_together_takes_both()
    {
        var (owner, member) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner, publish: false);

        await DataAsync(await VoteAsync(member, await PollAsync(owner, organization)));
        await DataAsync(await ApplyAsync(member, await WorkAsync(owner, organization)));
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Takes it away, and answers how it comes back.</summary>
    private async Task<Func<Task>> TakeAwayAsync(HttpClient owner, Guid organization, string how)
    {
        var page = $"{Organizations}/{organization}";

        switch (how)
        {
            case "archived":
                await DataAsync(await owner.PostAsJsonAsync($"{page}/archive", new { }));

                return async () => await DataAsync(await owner.PostAsJsonAsync($"{page}/restore", new { }));

            case "deleted":
                await DataAsync(await owner.DeleteAsync(page));

                return async () => await DataAsync(await owner.PostAsJsonAsync($"{page}/restore", new { }));

            default:
                var moderator = UserId.New();
                await DecideAsync(organization, found =>
                {
                    if (how == "hidden")
                    {
                        found.Hide("Is this real?", moderator, DateTimeOffset.UtcNow);
                    }
                    else
                    {
                        found.Suspend("Asks for fees.", moderator, DateTimeOffset.UtcNow);
                    }
                });

                return () => DecideAsync(organization, found => found.Clear(moderator, DateTimeOffset.UtcNow));
        }
    }

    private async Task DecideAsync(Guid organization, Action<Organization> decide)
    {
        using var scope = Factory.Services.CreateScope();
        var id = OrganizationId.From(organization);

        decide(await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<Organization>().SingleAsync(found => found.Id == id));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task<HttpResponseMessage> VoteAsync(
        HttpClient person, Guid poll, int option = 0, string? key = null)
    {
        var options = (await DataAsync(await person.GetAsync($"{Polls}/{poll}"))).GetProperty("options");

        return await person.PostAsJsonAsync($"{Polls}/{poll}/responses", new
        {
            selectedOptionIds = new[] { options[option].GetProperty("optionId").GetGuid() },
            idempotencyKey = key
        });
    }

    private static Task<HttpResponseMessage> ApplyAsync(HttpClient person, Guid work) =>
        person.PostAsJsonAsync($"{Work}/{work}/applications", new
        {
            answers = new Dictionary<string, string> { ["why"] = "I live next door." }
        });

    private static async Task<Guid> PollAsync(HttpClient owner, Guid organization, bool allowsChange = false) =>
        (await DataAsync(await owner.PostAsJsonAsync(Polls, new
        {
            question = "Should we move the meeting?",
            votingType = "SingleChoice",
            audience = "Public",
            organizationId = organization,
            options = new[] { new { label = "Yes" }, new { label = "No" } },
            showResultsBeforeClose = true,
            allowsChange,
            publish = true
        }))).GetProperty("pollId").GetGuid();

    private static async Task<Guid> WorkAsync(HttpClient owner, Guid organization) =>
        (await DataAsync(await owner.PostAsJsonAsync(Work, new
        {
            organizationId = organization,
            title = "Foodbank stewards",
            description = "Help us run the foodbank.",
            cause = "Food poverty",
            countryCode = "GB",
            cityName = "London",
            startsAt = DateTimeOffset.UtcNow.AddDays(14),
            endsAt = DateTimeOffset.UtcNow.AddDays(14).AddHours(4),
            publish = true
        }))).GetProperty("opportunityId").GetGuid();

    private static async Task<Guid> OrganizationAsync(HttpClient owner, bool publish = true)
    {
        var organization = (await DataAsync(await owner.PostAsJsonAsync(Organizations, new
        {
            name = $"Association of Helpers {Guid.NewGuid():N}",
            summary = "People who help each other.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            membershipPolicy = "Open"
        }))).GetProperty("organizationId").GetGuid();

        if (publish)
        {
            await DataAsync(await owner.PostAsJsonAsync($"{Organizations}/{organization}/publish", new { }));
        }

        return organization;
    }

    private async Task<HttpClient> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return client;
    }

    private static async Task ShouldBeRefusedAsync(HttpResponseMessage response, string code)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        using var document = JsonDocument.Parse(body);
        document.RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue("the body says why it was not: {0}", body);

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
