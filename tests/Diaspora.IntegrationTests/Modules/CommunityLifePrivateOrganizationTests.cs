using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Who can open a private organization, over HTTP.
/// <para>
/// <b>Until 22 Dec 2026 only the people who ran it could.</b> An invitation is answered on the
/// organization's page, and that page told the person invited that the organization did not exist.
/// Its ordinary members were told the same, though it was on the list of organizations they belong
/// to.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifePrivateOrganizationTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifePrivateOrganizationTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Members ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task It_opens_for_its_members_and_for_nobody_else()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await JoinAsync(member, organizationId);

        // Open to the stranger first, or being shut out afterwards says nothing about being private.
        (await OpenAsync(stranger, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);

        await ChangeAsync(owner, organizationId, new { visibility = "Private" });

        var read = await DataAsync(await OpenAsync(member, organizationId));

        Text(read, "visibility").Should().Be("Private");
        Text(read, "viewerMembershipStatus").Should().Be("Active");
        Text(read, "viewerMembershipRole").Should().Be("Member");

        await ShouldNotFindAsync(await OpenAsync(stranger, organizationId));
        await ShouldNotFindAsync(await Factory.CreateClient().GetAsync(Page(organizationId)));

        // And it closes behind them.
        await LeaveAsync(member, organizationId);
        await ShouldNotFindAsync(await OpenAsync(member, organizationId));
    }

    /// <summary>
    /// Renewing is joining again, from the page. So somebody whose time ran out still has to reach it.
    /// </summary>
    [Fact]
    public async Task Somebody_whose_membership_ran_out_can_open_it_and_renew()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(member, organizationId);

        await ChangeAsync(owner, organizationId, new { visibility = "Private" });
        await LapseAsync(membershipId);

        var read = await DataAsync(await OpenAsync(member, organizationId));

        Text(read, "viewerMembershipStatus").Should().BeNull("they are not a member until they renew");

        (await JoinAsync(member, organizationId)).Should().Be(membershipId, "it is the same membership");
    }

    // ── Invitations ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_invited_can_open_it_accept_and_stay()
    {
        var owner = await PersonAsync();
        var invited = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, new { visibility = "Private" });

        await ShouldNotFindAsync(await OpenAsync(invited, organizationId));

        var membershipId = await InviteAsync(owner, organizationId, invited);

        Text(await DataAsync(await OpenAsync(invited, organizationId)), "viewerMembershipStatus")
            .Should().BeNull("they have not answered yet");

        await AnswerAsync(invited, organizationId, membershipId, approve: true);

        Text(await DataAsync(await OpenAsync(invited, organizationId)), "viewerMembershipStatus")
            .Should().Be("Active");
    }

    [Fact]
    public async Task Declining_the_invitation_closes_it_again()
    {
        var owner = await PersonAsync();
        var invited = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, new { visibility = "Private" });
        var membershipId = await InviteAsync(owner, organizationId, invited);

        (await OpenAsync(invited, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);

        await AnswerAsync(invited, organizationId, membershipId, approve: false);

        await ShouldNotFindAsync(await OpenAsync(invited, organizationId));
    }

    // ── Everybody else ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Asking is not being let in.</b> Anybody who knows the identifier can ask, so a request that
    /// opened the page would open it to them all.
    /// </summary>
    [Fact]
    public async Task Somebody_waiting_for_an_answer_cannot_open_it()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, new { membershipPolicy = "RequestToJoin" });

        var asked = await DataAsync(await PostAsync(asker, $"{Page(organizationId)}/members"));

        Text(asked, "status").Should().Be("Requested");

        await ChangeAsync(owner, organizationId, new { visibility = "Private" });

        await ShouldNotFindAsync(await OpenAsync(asker, organizationId));

        await AnswerAsync(
            owner, organizationId, asked.GetProperty("membershipId").GetGuid(), approve: true);

        (await OpenAsync(asker, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// <b>Open to join is not open to everybody once it is private.</b> A membership opens the page,
    /// so a stranger who could join by the identifier alone would have let themselves in.
    /// </summary>
    [Fact]
    public async Task Nobody_joins_it_without_being_invited()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var former = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await JoinAsync(former, organizationId);
        await LeaveAsync(former, organizationId);
        await ChangeAsync(owner, organizationId, new { visibility = "Private" });

        await ShouldNotFindAsync(await PostAsync(stranger, $"{Page(organizationId)}/members"));
        await ShouldNotFindAsync(await PostAsync(former, $"{Page(organizationId)}/members"));

        (await StatusAsync(organizationId, stranger)).Should().BeNull("nothing was written");
        (await StatusAsync(organizationId, former)).Should().Be(MembershipStatus.Left);

        // Somebody invited who presses Join is handed the invitation they already have.
        await InviteAsync(owner, organizationId, stranger);

        Text(await DataAsync(await PostAsync(stranger, $"{Page(organizationId)}/members")), "status")
            .Should().Be("Invited");
    }

    /// <summary>Taking a page down closes it to its members too: that is not the same as private.</summary>
    [Fact]
    public async Task One_that_is_archived_opens_only_for_the_people_who_run_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await JoinAsync(member, organizationId);
        await DataAsync(await PostAsync(owner, $"{Page(organizationId)}/archive"));

        await ShouldNotFindAsync(await OpenAsync(member, organizationId));
        (await OpenAsync(owner, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    /// <summary>
    /// A published organization anybody may join, then changed as asked. Publishing makes a private
    /// one public, so being private can only come afterwards.
    /// </summary>
    private static async Task<Guid> OrganizationAsync(Person owner, object? then = null)
    {
        var created = await DataAsync(await PostAsync(
            owner,
            $"{Root}/organizations",
            new
            {
                name = $"Test Association {Guid.NewGuid():N}",
                summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London",
                mission = "To look after each other.",
                membershipPolicy = "Open"
            }));

        var organizationId = created.GetProperty("organizationId").GetGuid();

        await DataAsync(await PostAsync(owner, $"{Page(organizationId)}/publish"));

        if (then is not null)
        {
            await ChangeAsync(owner, organizationId, then);
        }

        return organizationId;
    }

    private static string Page(Guid organizationId) => $"{Root}/organizations/{organizationId}";

    private static Task<HttpResponseMessage> OpenAsync(Person person, Guid organizationId) =>
        person.Client.GetAsync(Page(organizationId));

    private static async Task ChangeAsync(Person owner, Guid organizationId, object change) =>
        await DataAsync(await owner.Client.PatchAsJsonAsync(Page(organizationId), change, JsonOptions));

    private static async Task<Guid> JoinAsync(Person person, Guid organizationId)
    {
        var joined = await DataAsync(await PostAsync(person, $"{Page(organizationId)}/members"));

        Text(joined, "status").Should().Be("Active", "an open organization admits at once");

        return joined.GetProperty("membershipId").GetGuid();
    }

    private static async Task LeaveAsync(Person person, Guid organizationId) =>
        await DataAsync(await person.Client.DeleteAsync($"{Page(organizationId)}/members/me"));

    private static async Task<Guid> InviteAsync(Person owner, Guid organizationId, Person invited)
    {
        var invitation = await DataAsync(await PostAsync(
            owner, $"{Page(organizationId)}/members/invitations", new { memberUserId = invited.Id }));

        Text(invitation, "status").Should().Be("Invited");

        return invitation.GetProperty("membershipId").GetGuid();
    }

    private static async Task AnswerAsync(
        Person person, Guid organizationId, Guid membershipId, bool approve) =>
        await DataAsync(await PostAsync(
            person, $"{Page(organizationId)}/members/{membershipId}/decision", new { approve }));

    /// <summary>What the renewal sweep does to a membership whose time has run out.</summary>
    private async Task LapseAsync(Guid membershipId)
    {
        var id = OrganizationMembershipId.From(membershipId);

        using var scope = Factory.Services.CreateScope();

        var database = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var membership = await database.Set<OrganizationMembership>().SingleAsync(row => row.Id == id);

        membership.MoveTo(MembershipStatus.Lapsed, Guid.NewGuid(), DateTimeOffset.UtcNow)
            .IsSuccess.Should().BeTrue();

        await database.SaveChangesAsync();
    }

    private async Task<MembershipStatus?> StatusAsync(Guid organizationId, Person person)
    {
        var organization = OrganizationId.From(organizationId);
        var member = UserId.From(person.Id);

        using var scope = Factory.Services.CreateScope();

        return (await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<OrganizationMembership>()
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.OrganizationId == organization && row.MemberUserId == member))
            ?.Status;
    }

    private static Task<HttpResponseMessage> PostAsync(Person person, string url, object? body = null) =>
        person.Client.PostAsJsonAsync(url, body ?? new { }, JsonOptions);

    private static async Task ShouldNotFindAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be("community-life.organization.not-found");
    }

    /// <summary>A text member, or null whether the response left it out or sent it as null.</summary>
    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {body}");

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
