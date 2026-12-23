using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Recommendations.Domain.Candidates;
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
    private const string Programmes = "/api/v1/communities";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifePrivateOrganizationTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Publishing ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Private from its first day.</b> A draft cannot hold the answer, so publishing asks for it. Left
    /// out, it opens to everybody, which is what an app from before the question expects.
    /// </summary>
    [Theory]
    [InlineData(null, "Public", true, true)]
    [InlineData("Public", "Public", true, true)]
    [InlineData("unlisted", "Unlisted", false, true)]
    [InlineData("Private", "Private", false, false)]
    public async Task Publishing_it_says_who_can_find_it(
        string? asked, string visibility, bool isListed, bool opensForAnybody)
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var draft = await DraftAsync(owner);

        var published = await DataAsync(await PostAsync(
            owner, $"{Page(draft.Id)}/publish", asked is null ? new { } : new { visibility = asked }));

        Text(published, "status").Should().Be("Published");
        Text(published, "visibility").Should().Be(visibility);

        (await FoundAsync(stranger, draft.Name)).Should().Be(isListed);
        (await OpenAsync(stranger, draft.Id)).StatusCode.Should().Be(
            opensForAnybody ? HttpStatusCode.OK : HttpStatusCode.NotFound);

        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(draft.Id)).Should().Be(isListed ? true : null);
    }

    /// <summary>
    /// A word nobody recognises must not be passed over: an organization meant to be private would open
    /// to everybody.
    /// </summary>
    [Fact]
    public async Task A_misspelled_answer_is_refused_and_nothing_changes()
    {
        var owner = await PersonAsync();
        var draft = await DraftAsync(owner);

        await ShouldRefuseTheAnswerAsync(
            await PostAsync(owner, $"{Page(draft.Id)}/publish", new { visibility = "Privat" }));

        Text(await DataAsync(await OpenAsync(owner, draft.Id)), "status").Should().Be("Draft");

        await DataAsync(await PostAsync(owner, $"{Page(draft.Id)}/publish"));

        await ShouldRefuseTheAnswerAsync(await owner.Client.PatchAsJsonAsync(
            Page(draft.Id), new { visibility = "Privat" }, JsonOptions));

        Text(await DataAsync(await OpenAsync(owner, draft.Id)), "visibility").Should().Be("Public");
    }

    // ── What the rest of the platform shows ─────────────────────────────────────────────────

    /// <summary>
    /// Recommendations keeps a copy of its name and summary, so it has to be told to stop showing them.
    /// </summary>
    [Fact]
    public async Task Closing_it_takes_it_out_of_recommendations_and_opening_it_brings_it_back()
    {
        var owner = await PersonAsync();
        var invited = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(organizationId)).Should().BeTrue();

        await ChangeAsync(owner, organizationId, new { visibility = "Private" });
        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(organizationId)).Should().BeFalse();

        // Everybody who joins refreshes how popular it is, and that is not a publication.
        await AnswerAsync(
            invited, organizationId, await InviteAsync(owner, organizationId, invited), approve: true);
        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(organizationId)).Should().BeFalse("somebody it invited changes nothing");

        await ChangeAsync(owner, organizationId, new { visibility = "Public" });
        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(organizationId)).Should().BeTrue();

        await DataAsync(await PostAsync(owner, $"{Page(organizationId)}/archive"));
        await Factory.DrainOutboxAsync();
        (await IsRecommendedAsync(organizationId)).Should().BeFalse("an archived page opens for nobody");
    }

    /// <summary>Lifting a suspension publishes an organization again. A private one stays private.</summary>
    [Fact]
    public async Task Lifting_a_suspension_does_not_open_a_private_one()
    {
        var owner = await PersonAsync();
        var organizationId = await PublishedAsync(owner, "Private");

        await MoveAsync(organizationId, OrganizationStatus.Suspended);
        await MoveAsync(organizationId, OrganizationStatus.Published);
        await Factory.DrainOutboxAsync();

        Text(await DataAsync(await OpenAsync(owner, organizationId)), "status").Should().Be("Published");
        (await IsRecommendedAsync(organizationId)).Should().BeNull("nobody was told that it exists");
    }

    /// <summary>
    /// <b>A public paid programme is no more public than its organization.</b> Whoever could not open the
    /// one does not find the other.
    /// </summary>
    [Fact]
    public async Task Its_paid_programme_closes_with_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var supporter = await PersonAsync();
        var stranger = await PersonAsync();
        var draft = await DraftAsync(owner);

        await DataAsync(await PostAsync(owner, $"{Page(draft.Id)}/publish"));
        await JoinAsync(member, draft.Id);
        await SupportAsync(supporter, draft.Id, await FreeTierAsync(owner, draft.Id));

        (await ProgrammeShownAsync(stranger, draft)).Should().Equal(EveryProgrammeRead, "it is still public");

        await ChangeAsync(owner, draft.Id, new { visibility = "Private" });

        (await ProgrammeShownAsync(stranger, draft)).Should().BeEmpty();
        (await ProgrammeShownAsync(member, draft)).Should().Equal(EveryProgrammeRead);

        // They support it without belonging to it, and keep the page they do that from.
        (await ProgrammeShownAsync(supporter, draft)).Should().Equal("programme");

        // Unlisted is the middle way: whoever has the address can open it, and no list shows it.
        await ChangeAsync(owner, draft.Id, new { visibility = "Unlisted" });

        (await ProgrammeShownAsync(stranger, draft)).Should().Equal("programme", "tiers", "dashboard");
    }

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

    /// <summary>
    /// Whoever saw what its programme offers before it closed still knows what to ask for. Applying asks what the
    /// page of the programme asks, because whoever holds a membership in it can open that page.
    /// </summary>
    [Fact]
    public async Task Nobody_applies_to_its_programme_who_cannot_open_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var tierId = await FreeTierAsync(owner, organizationId);

        await JoinAsync(member, organizationId);
        await ChangeAsync(owner, organizationId, new { visibility = "Private" });

        await ShouldNotFindAsync(
            await ApplyAsync(stranger, organizationId, tierId), "communities.membership-programme.not-found");
        await SupportAsync(member, organizationId, tierId);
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

    /// <summary>A published organization anybody may join, then changed as asked.</summary>
    private static async Task<Guid> OrganizationAsync(Person owner, object? then = null)
    {
        var organizationId = await PublishedAsync(owner);

        if (then is not null)
        {
            await ChangeAsync(owner, organizationId, then);
        }

        return organizationId;
    }

    private static async Task<Guid> PublishedAsync(Person owner, string? visibility = null)
    {
        var draft = await DraftAsync(owner);

        await DataAsync(await PostAsync(owner, $"{Page(draft.Id)}/publish", new { visibility }));

        return draft.Id;
    }

    private sealed record Named(Guid Id, string Name);

    private static async Task<Named> DraftAsync(Person owner)
    {
        var name = $"Test Association {Guid.NewGuid():N}";

        var created = await DataAsync(await PostAsync(
            owner,
            $"{Root}/organizations",
            new
            {
                name,
                summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London",
                mission = "To look after each other.",
                membershipPolicy = "Open"
            }));

        return new Named(created.GetProperty("organizationId").GetGuid(), name);
    }

    private static string Page(Guid organizationId) => $"{Root}/organizations/{organizationId}";

    /// <summary>Whether searching for it by name lists it.</summary>
    private static async Task<bool> FoundAsync(Person person, string name)
    {
        var page = await DataAsync(await person.Client.GetAsync(
            $"{Root}/organizations?q={Uri.EscapeDataString(name)}"));

        return page.GetProperty("items").EnumerateArray().Any(row => Text(row, "name") == name);
    }

    /// <summary>Whether recommendations shows it, or null when it was never told of it.</summary>
    private Task<bool?> IsRecommendedAsync(Guid organizationId) =>
        Factory.ReadAsync(async db => (await db.Set<RecommendationCandidate>()
            .AsNoTracking()
            .SingleOrDefaultAsync(row => row.Target.TargetId == organizationId))
            ?.IsActive);

    /// <summary>What a moderation decision, or lifting one, does to its status.</summary>
    private async Task MoveAsync(Guid organizationId, OrganizationStatus status)
    {
        using var scope = Factory.Services.CreateScope();

        var organization = await scope.ServiceProvider.GetRequiredService<IOrganizationRepository>()
            .GetAsync(OrganizationId.From(organizationId));

        organization!.MoveTo(status, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── Its paid programme ──────────────────────────────────────────────────────────────────

    private static readonly string[] EveryProgrammeRead =
        ["programme", "tiers", "dashboard", "search", "discover"];

    /// <summary>Which of the reads that show a paid programme show this organization's to somebody.</summary>
    private static async Task<IReadOnlyList<string>> ProgrammeShownAsync(Person person, Named organization)
    {
        var reads = new (string Name, string Url)[]
        {
            ("programme", $"{Programmes}/{organization.Id}/membership"),
            ("tiers", $"{Programmes}/{organization.Id}/membership/tiers"),
            ("dashboard", $"{Programmes}/organizations/{organization.Id}/dashboard"),
            ("search", $"{Programmes}/search?types=membership&q={Uri.EscapeDataString(organization.Name)}"),
            ("discover", $"{Programmes}/memberships/discover?query={Uri.EscapeDataString(organization.Name)}")
        };

        var shown = new List<string>();

        foreach (var (name, url) in reads)
        {
            var response = await person.Client.GetAsync(url);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                continue;
            }

            if ((await DataAsync(response)).GetRawText()
                .Contains(organization.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                shown.Add(name);
            }
        }

        return shown;
    }

    private static async Task<Guid> FreeTierAsync(Person owner, Guid organizationId)
    {
        var programme = await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Programmes}/{organizationId}/membership",
            new
            {
                summary = "Join us.",
                visibility = "Public",
                isOpen = true,
                requiresApproval = false,
                tiers = new[] { new { name = "Supporter", billingPeriod = "Yearly", sortOrder = 0 } }
            },
            JsonOptions));

        return programme.GetProperty("tiers")[0].GetProperty("tierId").GetGuid();
    }

    private static async Task SupportAsync(Person person, Guid organizationId, Guid tierId) =>
        await DataAsync(await ApplyAsync(person, organizationId, tierId));

    private static Task<HttpResponseMessage> ApplyAsync(Person person, Guid organizationId, Guid tierId) =>
        PostAsync(person, $"{Programmes}/{organizationId}/memberships/applications", new { tierId });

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

    private static async Task ShouldRefuseTheAnswerAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be("community-life.organization.visibility-invalid");
        Text(problem.RootElement, "detail").Should().Be("Choose who can find your organization.");
    }

    private static async Task ShouldNotFindAsync(
        HttpResponseMessage response, string code = "community-life.organization.not-found")
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);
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
