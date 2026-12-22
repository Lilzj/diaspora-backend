using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Handing an organization over, over HTTP: an owner asks a member, and nothing changes until that member
/// says yes (owner's decision, 22 Dec 2026).
/// <para>
/// Until then an owner made somebody else the owner, who found out afterwards. The only owner of an
/// organization that other people belong to can neither leave it nor delete their account, so it was given
/// to people who had not agreed to that.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class OrganizationOwnershipTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    private const string AskedToTakeOver = "You are asked to take over an organisation";
    private const string NewOwner = "Your organisation has a new owner";
    private const string OfferDeclined = "Your offer to hand over an organisation was declined";
    private const string NewRole = "You have a new role";

    private const string NotOpen = "community-life.ownership.offer-not-open";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public OrganizationOwnershipTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The two answers ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_member_who_accepts_becomes_the_owner_and_whoever_asked_an_administrator()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);

        var offer = await OfferAsync(owner, organization, member, "You know everybody here.");

        // Asked, and nothing more.
        (await RolesAsync(owner, organization, owner, member)).Should().Equal("Owner", "Member");

        var theirs = await LatestAsync(member, organization);
        theirs!.Value.GetProperty("offerId").GetGuid().Should().Be(offer);
        theirs.Value.GetProperty("organizationName").GetString().Should().Be(organization.Name);
        theirs.Value.GetProperty("isForYou").GetBoolean().Should().BeTrue();
        theirs.Value.GetProperty("message").GetString().Should().Be("You know everybody here.");
        (theirs.Value.GetProperty("expiresAt").GetDateTimeOffset()
                - theirs.Value.GetProperty("offeredAt").GetDateTimeOffset())
            .Should().Be(TimeSpan.FromDays(14));

        (await LatestAsync(owner, organization))!.Value.GetProperty("isForYou").GetBoolean().Should().BeFalse();

        var asked = (await NoticesAsync(member, organization, AskedToTakeOver)).Should().ContainSingle().Subject;
        asked.Body.Should().StartWith($"The owner of {organization.Name} has asked you to take it over.");
        asked.Route.Should().Be($"/community-life/org/ownership/{organization.Id}");

        await SucceedsAsync(await AnswerAsync(member, organization, offer, "accept"));

        (await RolesAsync(member, organization, owner, member)).Should().Equal("Administrator", "Owner");

        (await NoticesAsync(owner, organization, NewOwner)).Should().ContainSingle()
            .Which.Route.Should().Be($"/community-life/org/{organization.Id}");
        (await NoticesAsync(member, organization, NewRole)).Should().BeEmpty("they gave themselves this one, by saying yes");
        (await NoticesAsync(owner, organization, NewRole)).Should().BeEmpty();

        (await LatestAsync(member, organization)).Should().BeNull("it has been answered");
        (await LatestAsync(owner, organization)).Should().BeNull("they do not own it any more");

        // Which is often what it was for.
        await SucceedsAsync(await owner.Client.DeleteAsync($"{Root}/organizations/{organization.Id}/members/me"));
    }

    [Fact]
    public async Task A_member_who_declines_changes_nothing_and_the_owner_reads_why()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);

        var offer = await OfferAsync(owner, organization, member);
        await SucceedsAsync(await AnswerAsync(
            member, organization, offer, "decline", new { reason = "I am moving away in March." }));

        (await RolesAsync(owner, organization, owner, member)).Should().Equal("Owner", "Member");
        (await LatestAsync(member, organization)).Should().BeNull("it has been answered");

        var answer = await LatestAsync(owner, organization);
        answer!.Value.GetProperty("status").GetString().Should().Be("Declined");
        answer.Value.GetProperty("declineReason").GetString().Should().Be("I am moving away in March.");

        var notice = (await NoticesAsync(owner, organization, OfferDeclined)).Should().ContainSingle().Subject;
        notice.Body.Should().NotContain("March", "the page has the reason, and shows it to owners only");
        notice.Route.Should().Be($"/community-life/org/ownership/{organization.Id}");

        // Somebody else can be asked at once.
        await OfferAsync(owner, organization, await JoinedAsync(owner, organization));

        (await LatestAsync(owner, organization))!.Value.GetProperty("status").GetString().Should().Be("Offered");
    }

    // ── One at a time ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task One_member_is_asked_at_a_time_and_an_offer_can_be_taken_back()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);
        var other = await JoinedAsync(owner, organization);

        var offer = await OfferAsync(owner, organization, member);

        await RefusedAsync(
            await TryOfferAsync(owner, organization, other),
            HttpStatusCode.Conflict,
            "community-life.ownership.offer-already-open");

        await SucceedsAsync(await owner.Client.DeleteAsync($"{Offers(organization)}/{offer}"));

        (await LatestAsync(member, organization)).Should().BeNull();
        (await LatestAsync(owner, organization)).Should().BeNull("nothing came of it");
        await RefusedAsync(
            await AnswerAsync(member, organization, offer, "accept"), HttpStatusCode.Conflict, NotOpen);

        await OfferAsync(owner, organization, other);

        (await LatestAsync(other, organization)).Should().NotBeNull();
        (await LatestAsync(member, organization)).Should().BeNull();
    }

    /// <summary>
    /// Nothing marks an offer that has run out, and only one row may say that it is open. So the next offer
    /// has to close the last one before it can be made.
    /// </summary>
    [Fact]
    public async Task An_offer_nobody_answers_runs_out_and_the_owner_can_ask_again()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);

        var offer = await OfferAsync(owner, organization, member);
        await RunOutAsync(offer);

        (await LatestAsync(member, organization)).Should().BeNull();
        await RefusedAsync(
            await AnswerAsync(member, organization, offer, "accept"), HttpStatusCode.Conflict, NotOpen);
        (await LatestAsync(owner, organization))!.Value.GetProperty("status").GetString().Should().Be("Expired");

        var again = await OfferAsync(owner, organization, member);

        (await StoredAsync(organization)).Should().BeEquivalentTo([(offer, "Expired"), (again, "Offered")]);
        await SucceedsAsync(await AnswerAsync(member, organization, again, "accept"));
    }

    // ── Who can ask, who can be asked, and who can answer ───────────────────────────────────────

    [Fact]
    public async Task Only_the_member_who_was_asked_can_answer_and_nobody_else_learns_of_it()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);
        var administrator = await JoinedAsync(owner, organization, "Administrator");
        var stranger = await PersonAsync();

        var offer = await OfferAsync(owner, organization, member);

        foreach (var person in new[] { administrator, stranger, owner })
        {
            foreach (var answer in new[] { "accept", "decline" })
            {
                await RefusedAsync(
                    await AnswerAsync(person, organization, offer, answer), HttpStatusCode.Conflict, NotOpen);
            }
        }

        (await LatestAsync(administrator, organization)).Should().BeNull();
        (await LatestAsync(stranger, organization)).Should().BeNull();

        await RefusedAsync(
            await TryOfferAsync(administrator, organization, member),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-owner");
        await RefusedAsync(
            await administrator.Client.DeleteAsync($"{Offers(organization)}/{offer}"),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-owner");

        (await LatestAsync(member, organization)).Should().NotBeNull("nobody could touch it");
    }

    [Fact]
    public async Task Only_somebody_who_belongs_and_does_not_own_it_can_be_asked()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var elsewhere = await OrganizationAsync(owner);

        var member = await JoinedAsync(owner, organization);
        var former = await JoinedAsync(owner, organization);
        var outsider = await JoinedAsync(owner, elsewhere);

        var founder = await MembershipIdAsync(owner, organization, owner);
        var gone = await MembershipIdAsync(owner, organization, former);
        await SucceedsAsync(await owner.Client.DeleteAsync($"{Root}/organizations/{organization.Id}/members/{gone}"));

        foreach (var membershipId in new[]
                 {
                     founder, gone, await MembershipIdAsync(owner, elsewhere, outsider), Guid.NewGuid()
                 })
        {
            await RefusedAsync(
                await owner.Client.PostAsJsonAsync(Offers(organization), new { membershipId }, JsonOptions),
                HttpStatusCode.BadRequest,
                "community-life.ownership.offer-recipient-invalid");
        }

        await OfferAsync(owner, organization, member);
    }

    /// <summary>
    /// Running an organization takes a checked identity, so accepting does. Saying no takes nothing: a
    /// member who cannot accept is not left with a question they cannot answer.
    /// </summary>
    [Fact]
    public async Task A_member_nobody_has_checked_can_say_no_and_not_yes()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var (_, newcomer) = await RegisterAndVerifyAsync();
        var member = await JoinAsync(PersonFrom(newcomer), organization);

        var offer = await OfferAsync(owner, organization, member);

        (await AnswerAsync(member, organization, offer, "accept")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await RolesAsync(owner, organization, owner, member)).Should().Equal("Owner", "Member");

        await SucceedsAsync(await AnswerAsync(member, organization, offer, "decline"));
    }

    // ── What else ends one ──────────────────────────────────────────────────────────────────────

    /// <summary>Nothing goes looking for open offers when one of these happens. It is asked on the way in.</summary>
    [Fact]
    public async Task An_offer_ends_when_the_member_leaves_and_when_the_organization_is_archived()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var leaving = await JoinedAsync(owner, organization);
        var staying = await JoinedAsync(owner, organization);

        var first = await OfferAsync(owner, organization, leaving);
        await SucceedsAsync(await leaving.Client.DeleteAsync($"{Root}/organizations/{organization.Id}/members/me"));

        (await LatestAsync(leaving, organization)).Should().BeNull();
        await RefusedAsync(
            await AnswerAsync(leaving, organization, first, "accept"), HttpStatusCode.Conflict, NotOpen);

        // Nor is it in the way of the next one.
        var second = await OfferAsync(owner, organization, staying);
        await SucceedsAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/archive", new { reason = "Wound up." }, JsonOptions));

        (await LatestAsync(staying, organization)).Should().BeNull();
        await RefusedAsync(
            await AnswerAsync(staying, organization, second, "accept"), HttpStatusCode.Conflict, NotOpen);
    }

    /// <summary>
    /// Bringing somebody back undoes all of a removal, so what they were asked counts again. Not once the
    /// owner has asked somebody else.
    /// </summary>
    [Fact]
    public async Task An_offer_counts_again_when_a_removed_member_is_brought_back_before_anybody_else_is_asked()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization);
        var other = await JoinedAsync(owner, organization);
        var membership = $"{Root}/organizations/{organization.Id}/members/"
            + await MembershipIdAsync(owner, organization, member);

        var offer = await OfferAsync(owner, organization, member);
        await SucceedsAsync(await owner.Client.DeleteAsync(membership));

        (await LatestAsync(owner, organization)).Should().BeNull("the owner can ask somebody else");
        (await LatestAsync(member, organization)).Should().BeNull();
        await RefusedAsync(
            await AnswerAsync(member, organization, offer, "accept"), HttpStatusCode.Conflict, NotOpen);

        await SucceedsAsync(await owner.Client.PostAsync($"{membership}/restore", null));

        foreach (var person in new[] { owner, member })
        {
            (await LatestAsync(person, organization))!.Value.GetProperty("offerId").GetGuid().Should().Be(offer);
        }

        // Removed again, and this time somebody else is asked before they are back.
        await SucceedsAsync(await owner.Client.DeleteAsync(membership));
        var next = await OfferAsync(owner, organization, other);
        await SucceedsAsync(await owner.Client.PostAsync($"{membership}/restore", null));

        (await LatestAsync(member, organization)).Should().BeNull();
        await RefusedAsync(
            await AnswerAsync(member, organization, offer, "accept"), HttpStatusCode.Conflict, NotOpen);
        await SucceedsAsync(await AnswerAsync(other, organization, next, "accept"));
    }

    /// <summary>
    /// Both routes that change a role. The second is another module's, and sends this module's command. An
    /// app from before the offer uses the first, and is told what to do instead.
    /// </summary>
    [Fact]
    public async Task Nobody_is_made_the_owner_without_being_asked()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var member = await JoinedAsync(owner, organization, "Administrator");
        var membershipId = await MembershipIdAsync(owner, organization, member);

        const string mustBeOffered = "community-life.ownership.must-be-offered";

        await RefusedAsync(
            await owner.Client.PutAsJsonAsync(
                $"{Root}/organizations/{organization.Id}/members/{membershipId}/role", new { role = "Owner" }, JsonOptions),
            HttpStatusCode.Conflict,
            mustBeOffered);
        await RefusedAsync(
            await owner.Client.PostAsJsonAsync(
                $"/api/v1/communities/organizations/{organization.Id}/members/{member.Id}/role", new { role = "Owner" }, JsonOptions),
            HttpStatusCode.Conflict,
            mustBeOffered);

        (await RolesAsync(owner, organization, owner, member)).Should().Equal("Owner", "Administrator");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record Organization(Guid Id, string Name);

    /// <summary>What a member reads, and where it takes them.</summary>
    private sealed record Notice(string Body, string? Route);

    private static string Offers(Organization organization) =>
        $"{Root}/organizations/{organization.Id}/ownership-offers";

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return PersonFrom(auth);
    }

    private Person PersonFrom(AuthenticationResponse auth)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    /// <summary>One that is open, so that anybody belongs to it by asking.</summary>
    private static async Task<Organization> OrganizationAsync(Person owner)
    {
        var name = $"Test Association {Guid.NewGuid():N}";

        var created = await DataAsync(await owner.Client.PostAsJsonAsync(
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
            },
            JsonOptions));

        var organization = new Organization(created.GetProperty("organizationId").GetGuid(), name);

        await SucceedsAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/publish", new { }, JsonOptions));

        return organization;
    }

    private async Task<Person> JoinedAsync(Person owner, Organization organization, string role = "Member")
    {
        var person = await JoinAsync(await PersonAsync(), organization);

        if (role != "Member")
        {
            var membershipId = await MembershipIdAsync(owner, organization, person);

            await SucceedsAsync(await owner.Client.PutAsJsonAsync(
                $"{Root}/organizations/{organization.Id}/members/{membershipId}/role", new { role }, JsonOptions));
        }

        return person;
    }

    private static async Task<Person> JoinAsync(Person person, Organization organization)
    {
        var joined = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members", new { }, JsonOptions));

        joined.GetProperty("status").GetString().Should().Be("Active");

        return person;
    }

    private static async Task<HttpResponseMessage> TryOfferAsync(
        Person asking, Organization organization, Person member, string? message = null)
    {
        var membershipId = await MembershipIdAsync(asking, organization, member);

        return await asking.Client.PostAsJsonAsync(Offers(organization), new { membershipId, message }, JsonOptions);
    }

    private static async Task<Guid> OfferAsync(
        Person owner, Organization organization, Person member, string? message = null)
    {
        var offer = await DataAsync(await TryOfferAsync(owner, organization, member, message));

        offer.GetProperty("status").GetString().Should().Be("Offered");

        return offer.GetProperty("offerId").GetGuid();
    }

    private static Task<HttpResponseMessage> AnswerAsync(
        Person person, Organization organization, Guid offer, string answer, object? body = null) =>
        body is null
            ? person.Client.PostAsync($"{Offers(organization)}/{offer}/{answer}", null)
            : person.Client.PostAsJsonAsync($"{Offers(organization)}/{offer}/{answer}", body, JsonOptions);

    /// <summary>The offer this person is shown, or null when there is none for them.</summary>
    private static async Task<JsonElement?> LatestAsync(Person person, Organization organization)
    {
        var offer = await DataAsync(await person.Client.GetAsync($"{Offers(organization)}/latest"));

        return offer.ValueKind == JsonValueKind.Null ? null : offer;
    }

    private static async Task<IReadOnlyList<JsonElement>> MembersAsync(Person administrator, Organization organization) =>
    [
        .. (await DataAsync(await administrator.Client.GetAsync(
                $"{Root}/organizations/{organization.Id}/members?limit=50")))
            .GetProperty("items").EnumerateArray()
    ];

    private static async Task<Guid> MembershipIdAsync(Person administrator, Organization organization, Person member) =>
        (await MembersAsync(administrator, organization))
            .Single(item => item.GetProperty("memberUserId").GetGuid() == member.Id)
            .GetProperty("membershipId").GetGuid();

    private static async Task<IEnumerable<string?>> RolesAsync(
        Person administrator, Organization organization, params Person[] people)
    {
        var members = await MembersAsync(administrator, organization);

        return people.Select(person => members
            .Single(item => item.GetProperty("memberUserId").GetGuid() == person.Id)
            .GetProperty("role").GetString());
    }

    private async Task RunOutAsync(Guid offer)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<OrganizationOwnershipOffer>()
            .Where(row => row.Id == OrganizationOwnershipOfferId.From(offer))
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private Task<List<(Guid, string)>> StoredAsync(Organization organization) =>
        Factory.ReadAsync(async db => (await db.Set<OrganizationOwnershipOffer>().AsNoTracking()
                .Where(row => row.OrganizationId == OrganizationId.From(organization.Id))
                .ToListAsync())
            .ConvertAll(row => (row.Id.Value, row.Status.ToString())));

    /// <summary>The person's notices about this organization under one title.</summary>
    private async Task<IReadOnlyList<Notice>> NoticesAsync(Person person, Organization organization, string title)
    {
        await Factory.DrainOutboxAsync();

        var inbox = await DataAsync(await person.Client.GetAsync("/api/v1/notifications?take=50"));

        return
        [
            .. inbox.GetProperty("items").EnumerateArray()
                .Where(item => Text(item, "entityType") == "organization"
                    && Text(item, "entityId") == organization.Id.ToString()
                    && Text(item, "title") == title)
                .Select(item => new Notice(Text(item, "body")!, Text(item, "targetRoute")))
        ];
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static async Task SucceedsAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(
            $"{response.RequestMessage?.Method} {response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: "
            + await response.Content.ReadAsStringAsync());

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        await SucceedsAsync(response);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
