using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// One invitation link opened several times at the same moment, on PostgreSQL.
/// <para>
/// <b>SQLite cannot lose this race</b>, because it lets one writer in at a time. Each fact asserts what has to
/// be true afterwards and not that two requests collided, so it holds however they happen to fall.
/// Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OrganizationInvitationLinkRaceTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Root = "/api/v1/community-life";

    private const int Rounds = 5;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public OrganizationInvitationLinkRaceTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task Of_several_people_opening_one_link_together_one_is_invited_and_the_rest_are_told()
    {
        var owner = await PersonAsync(verified: true);
        var organizationId = await OrganizationAsync(owner);
        var people = new List<Person>();

        for (var index = 0; index < 4; index++)
        {
            people.Add(await PersonAsync());
        }

        for (var round = 0; round < Rounds; round++)
        {
            var code = await LinkAsync(owner, organizationId);
            var responses = await Task.WhenAll(people.Select(person => OpenAsync(person, code)));

            // Whoever got in has an invitation from then on, and is shown it again in the later rounds
            // without using those links up. So of the ones still outside, exactly one gets in each time.
            var outside = responses.Zip(people).Where(pair => pair.First.StatusCode != HttpStatusCode.OK).ToList();

            outside.Should().HaveCount(Math.Max(0, people.Count - round - 1));

            foreach (var (response, _) in outside)
            {
                var body = await response.Content.ReadAsStringAsync();

                response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
                body.Should().Contain("community-life.invitation.used");
            }

            (await InvitedAsync(organizationId)).Should().HaveCount(Math.Min(people.Count, round + 1));
        }
    }

    [PostgresFact]
    public async Task One_person_opening_it_twice_at_once_has_one_invitation()
    {
        var owner = await PersonAsync(verified: true);
        var organizationId = await OrganizationAsync(owner);

        for (var round = 0; round < Rounds; round++)
        {
            var person = await PersonAsync();
            var code = await LinkAsync(owner, organizationId);
            var responses = await Task.WhenAll(OpenAsync(person, code), OpenAsync(person, code), OpenAsync(person, code));
            var memberships = new HashSet<Guid>();

            foreach (var response in responses)
            {
                memberships.Add((await DataAsync(response)).GetProperty("membershipId").GetGuid());
            }

            memberships.Should().ContainSingle();
            (await InvitedAsync(organizationId)).Should().HaveCount(round + 1).And.Contain(person.Id);
            (await Factory.ReadAsync(db => db.Set<OrganizationInvitationLink>().AsNoTracking()
                    .CountAsync(link => link.UsedByUserId == UserId.From(person.Id))))
                .Should().Be(1);
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private async Task<Person> PersonAsync(bool verified = false)
    {
        var (_, auth) = verified ? await RegisterVerifiedMemberAsync() : await RegisterAndVerifyAsync();
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static async Task<Guid> OrganizationAsync(Person owner)
    {
        var id = (await DataAsync(await owner.Client.PostAsJsonAsync($"{Root}/organizations", new
        {
            name = $"Ghana Union {Guid.NewGuid():N}",
            summary = "A body for the PostgreSQL suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London"
        }, JsonOptions))).GetProperty("organizationId").GetGuid();

        await DataAsync(await owner.Client.PostAsJsonAsync($"{Root}/organizations/{id}/publish", new { }, JsonOptions));

        return id;
    }

    private static async Task<string> LinkAsync(Person owner, Guid organizationId) =>
        (await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/invitation-links", new { }, JsonOptions)))
        .GetProperty("code").GetString()!;

    private static Task<HttpResponseMessage> OpenAsync(Person person, string code) =>
        person.Client.PostAsJsonAsync($"{Root}/invitation-links/open", new { code }, JsonOptions);

    /// <summary>Who holds an invitation, one entry for each row, so that a second one shows.</summary>
    private Task<List<Guid>> InvitedAsync(Guid organizationId) =>
        Factory.ReadAsync(async db => (await db.Set<OrganizationMembership>().AsNoTracking()
                .Where(row => row.OrganizationId == OrganizationId.From(organizationId) && row.InvitedBy != null)
                .ToListAsync())
            .ConvertAll(row => row.MemberUserId.Value));

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue($"{(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
