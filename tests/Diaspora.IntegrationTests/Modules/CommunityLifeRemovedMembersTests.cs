using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Removing somebody from an organization, and bringing them back — over HTTP, and down to the stored
/// row.
/// <para>
/// <b>Until 22 Dec 2026 a removal was final, by accident.</b> The documentation said an administrator
/// could undo one and the status machine allowed it, but no route did. The first test is every way
/// back there was, and each of them is refused.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeRemovedMembersTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";
    private const string Automations = "/api/v1/automations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifeRemovedMembersTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// The removed person cannot undo it, and nothing meant for somebody else undoes it by accident.
    /// That is right, and it is why the route the other tests use has to exist.
    /// </summary>
    [Fact]
    public async Task Joining_inviting_approving_and_changing_a_role_do_not_undo_a_removal()
    {
        var (owner, member, organizationId, membershipId) = await RemovedAsync();
        var row = $"{Root}/organizations/{organizationId}/members/{membershipId}";

        await ShouldRefuseAsync(
            await PostAsync(member, $"{Root}/organizations/{organizationId}/members"),
            HttpStatusCode.Forbidden,
            "community-life.membership.removed",
            "An administrator removed you from that organization.");

        await ShouldRefuseAsync(
            await PostAsync(
                owner,
                $"{Root}/organizations/{organizationId}/members/invitations",
                new { memberUserId = member.Id }),
            HttpStatusCode.Conflict,
            "community-life.membership.transition-invalid");

        await ShouldRefuseAsync(
            await PostAsync(owner, $"{row}/decision", new { approve = true }),
            HttpStatusCode.Conflict,
            "community-life.membership.not-pending");

        await ShouldRefuseAsync(
            await owner.Client.PutAsJsonAsync($"{row}/role", new { role = "Volunteer" }, JsonOptions),
            HttpStatusCode.Conflict,
            "community-life.membership.transition-invalid");

        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Removed);
    }

    [Fact]
    public async Task An_administrator_brings_back_somebody_who_was_removed()
    {
        var (owner, member, organizationId, membershipId) = await RemovedAsync(role: "Administrator");

        // Shut out first, or being let back in says nothing.
        (await EditAsync(member, organizationId)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await MembersAsync(owner, organizationId, "Removed")).Should().Equal(membershipId);
        MemberCount(await ReadAsync(owner, organizationId)).Should().Be(1);

        var restored = await DataAsync(await RestoreAsync(owner, organizationId, membershipId));

        Text(restored, "status").Should().Be("Active");
        Text(restored, "role").Should().Be("Administrator");

        // Asked again, because the answer to the change is written from the row in memory.
        var read = await ReadAsync(member, organizationId);

        Text(read, "viewerMembershipStatus").Should().Be("Active");
        Text(read, "viewerMembershipRole").Should().Be(
            "Administrator", "undoing a removal gives back what it took");
        MemberCount(read).Should().Be(2);
        read.GetProperty("statistics").GetProperty("administratorCount").GetInt32().Should().Be(2);
        (await EditAsync(member, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await MembersAsync(owner, organizationId, "Removed")).Should().BeEmpty();

        var stored = await StoredAsync(membershipId);

        stored.EndedAt.Should().BeNull();
        stored.History.Select(entry => (entry.Status, entry.ChangedBy?.Value)).Should().Equal(
            [
                (MembershipStatus.Active, null),
                (MembershipStatus.Removed, owner.Id),
                (MembershipStatus.Active, owner.Id)
            ],
            "the record keeps the removal, and who undid it");
    }

    /// <summary>
    /// A moderator may remove somebody. If they could also bring somebody back, they could overrule
    /// the administrator who removed them.
    /// </summary>
    [Fact]
    public async Task Only_an_administrator_brings_anybody_back()
    {
        var (owner, member, organizationId, membershipId) = await RemovedAsync();
        var moderator = await PersonAsync();
        var stranger = await PersonAsync();

        await ChangeRoleAsync(
            owner, organizationId, await JoinAsync(moderator, organizationId), "Moderator");

        await ShouldRefuseAsync(
            await RestoreAsync(moderator, organizationId, membershipId),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-administrator");

        foreach (var outsider in new[] { member, stranger })
        {
            await ShouldRefuseAsync(
                await RestoreAsync(outsider, organizationId, membershipId),
                HttpStatusCode.Forbidden,
                "community-life.organization.not-member");
        }

        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Removed);
    }

    /// <summary>
    /// <b>Somebody who left is not somebody who was removed.</b> Bringing them back would enrol a
    /// person who had walked away. The second refusal is what a slower administrator sees.
    /// </summary>
    [Fact]
    public async Task Nobody_is_brought_back_who_was_not_removed()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(member, organizationId);

        await DataAsync(await member.Client.DeleteAsync(
            $"{Root}/organizations/{organizationId}/members/me"));
        await ShouldRefuseAsNotRemovedAsync();
        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Left);

        await JoinAsync(member, organizationId);
        await RemoveAsync(owner, organizationId, membershipId);
        await DataAsync(await RestoreAsync(owner, organizationId, membershipId));
        await ShouldRefuseAsNotRemovedAsync();
        MemberCount(await ReadAsync(owner, organizationId)).Should().Be(2, "counted once");

        async Task ShouldRefuseAsNotRemovedAsync() => await ShouldRefuseAsync(
            await RestoreAsync(owner, organizationId, membershipId),
            HttpStatusCode.Conflict,
            "community-life.membership.not-removed",
            "That person is not removed. Somebody may have brought them back already.");
    }

    [Fact]
    public async Task A_removal_is_undone_only_through_the_organization_it_happened_in()
    {
        var (_, _, _, membershipId) = await RemovedAsync();
        var other = await PersonAsync();
        var othersOrganization = await OrganizationAsync(other);

        await ShouldRefuseAsync(
            await RestoreAsync(other, othersOrganization, membershipId),
            HttpStatusCode.NotFound,
            "community-life.membership.not-found");

        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Removed);
    }

    /// <summary>
    /// The app shows these sentences to whoever pressed Remove. The first used to say "You cannot
    /// grant a role above your own." and the second "Hand the organization to somebody else before
    /// leaving it."
    /// </summary>
    [Fact]
    public async Task A_refused_removal_says_why_in_words_about_removing()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var moderator = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var administratorsId = await JoinAsync(administrator, organizationId);

        await ChangeRoleAsync(owner, organizationId, administratorsId, "Administrator");
        await ChangeRoleAsync(
            owner, organizationId, await JoinAsync(moderator, organizationId), "Moderator");

        await ShouldRefuseAsync(
            await SendRemovalAsync(moderator, organizationId, administratorsId),
            HttpStatusCode.Forbidden,
            "community-life.membership.outranks-caller",
            "You cannot remove somebody whose role is above your own.");

        await ShouldRefuseAsync(
            await SendRemovalAsync(owner, organizationId, await SecondOwnerAsync(owner, organizationId)),
            HttpStatusCode.Conflict,
            "community-life.membership.owner-cannot-be-removed",
            "An owner cannot be removed. Their role has to change first.");
    }

    /// <summary>
    /// They made no request, and nobody told them they had been removed, so "Your membership has been
    /// approved" would be about nothing they did.
    /// </summary>
    [Fact]
    public async Task Whoever_is_brought_back_is_told_so_and_is_told_nothing_of_the_removal()
    {
        var (owner, member, organizationId, membershipId) = await RemovedAsync();

        await Factory.DrainOutboxAsync();
        (await NoticesAsync(member)).Should().Equal("You are now a member");

        await DataAsync(await RestoreAsync(owner, organizationId, membershipId));

        await Factory.DrainOutboxAsync();
        (await NoticesAsync(member)).Should().BeEquivalentTo(
            "You are now a member", "You are a member again");
    }

    /// <summary>An organization that greets whoever joins would greet somebody it already knows.</summary>
    [Fact]
    public async Task Bringing_somebody_back_sets_off_nothing_meant_for_a_newcomer()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var automation = await DataAsync(await PostAsync(
            owner,
            Automations,
            new
            {
                name = "Welcome new members",
                scope = new { ownerKind = "organization", ownerId = organizationId },
                trigger = new { key = "organization.memberJoined" },
                conditions = Array.Empty<object>(),
                actions = new[] { new { key = "notify.self" } },
                status = "ACTIVE",
                idempotencyKey = Guid.NewGuid().ToString("N")
            }));
        var automationId = automation.GetProperty("id").GetGuid();

        var membershipId = await JoinAsync(member, organizationId);
        await Factory.DrainOutboxAsync();
        var greeted = await RunsAsync(owner, automationId);
        greeted.Should().BePositive("somebody new joined");

        await RemoveAsync(owner, organizationId, membershipId);
        await DataAsync(await RestoreAsync(owner, organizationId, membershipId));
        await Factory.DrainOutboxAsync();
        (await RunsAsync(owner, automationId)).Should().Be(greeted, "nobody new did");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record Removal(Person Owner, Person Member, Guid OrganizationId, Guid MembershipId);

    /// <summary>Somebody who joined an open organization and was removed by its owner.</summary>
    private async Task<Removal> RemovedAsync(string role = "Member")
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(member, organizationId);

        if (role != "Member")
        {
            await ChangeRoleAsync(owner, organizationId, membershipId, role);
        }

        await RemoveAsync(owner, organizationId, membershipId);

        return new Removal(owner, member, organizationId, membershipId);
    }

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    /// <summary>A published organization owned by the caller, which anybody may join.</summary>
    private static async Task<Guid> OrganizationAsync(Person owner)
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

        await DataAsync(await PostAsync(owner, $"{Root}/organizations/{organizationId}/publish"));

        return organizationId;
    }

    private static async Task<Guid> JoinAsync(Person person, Guid organizationId)
    {
        var joined = await DataAsync(
            await PostAsync(person, $"{Root}/organizations/{organizationId}/members"));

        Text(joined, "status").Should().Be("Active", "an open organization admits at once");

        return joined.GetProperty("membershipId").GetGuid();
    }

    /// <summary>Somebody who accepted an invitation as an owner, which is the only way to have two.</summary>
    private async Task<Guid> SecondOwnerAsync(Person owner, Guid organizationId)
    {
        var second = await PersonAsync();
        var members = $"{Root}/organizations/{organizationId}/members";

        var invited = await DataAsync(await PostAsync(
            owner, $"{members}/invitations", new { memberUserId = second.Id, role = "Owner" }));

        var membershipId = invited.GetProperty("membershipId").GetGuid();

        await DataAsync(await PostAsync(second, $"{members}/{membershipId}/decision", new { approve = true }));

        return membershipId;
    }

    private static async Task ChangeRoleAsync(
        Person owner, Guid organizationId, Guid membershipId, string role) =>
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role",
            new { role },
            JsonOptions));

    private static Task<HttpResponseMessage> SendRemovalAsync(
        Person person, Guid organizationId, Guid membershipId) =>
        person.Client.DeleteAsync($"{Root}/organizations/{organizationId}/members/{membershipId}");

    private static async Task RemoveAsync(Person person, Guid organizationId, Guid membershipId) =>
        Text(await DataAsync(await SendRemovalAsync(person, organizationId, membershipId)), "status")
            .Should().Be("Removed");

    private static Task<HttpResponseMessage> RestoreAsync(
        Person person, Guid organizationId, Guid membershipId) =>
        PostAsync(person, $"{Root}/organizations/{organizationId}/members/{membershipId}/restore");

    /// <summary>What only an administrator of the organization may do.</summary>
    private static Task<HttpResponseMessage> EditAsync(Person person, Guid organizationId) =>
        person.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}",
            new { summary = "Edited by an administrator." },
            JsonOptions);

    private static async Task<JsonElement> ReadAsync(Person person, Guid organizationId) =>
        await DataAsync(await person.Client.GetAsync($"{Root}/organizations/{organizationId}"));

    private static async Task<IReadOnlyList<Guid>> MembersAsync(
        Person reader, Guid organizationId, string status)
    {
        var list = await DataAsync(await reader.Client.GetAsync(
            $"{Root}/organizations/{organizationId}/members?status={status}"));

        return
        [
            .. list.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("membershipId").GetGuid())
        ];
    }

    /// <summary>The titles of what this person was told about organizations.</summary>
    private static async Task<IReadOnlyList<string?>> NoticesAsync(Person person)
    {
        var inbox = await DataAsync(await person.Client.GetAsync(
            "/api/v1/notifications?category=organizations&limit=50"));

        return [.. inbox.GetProperty("items").EnumerateArray().Select(item => Text(item, "title"))];
    }

    private static async Task<int> RunsAsync(Person person, Guid automationId) =>
        (await DataAsync(await person.Client.GetAsync($"{Automations}/runs?automationId={automationId}")))
            .GetProperty("items").GetArrayLength();

    /// <summary>The row itself. The history is not on any response, so only the database can say.</summary>
    private async Task<OrganizationMembership> StoredAsync(Guid membershipId)
    {
        var id = OrganizationMembershipId.From(membershipId);

        using var scope = Factory.Services.CreateScope();

        return await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<OrganizationMembership>()
            .AsNoTracking()
            .SingleAsync(membership => membership.Id == id);
    }

    private static Task<HttpResponseMessage> PostAsync(Person person, string url, object? body = null) =>
        person.Client.PostAsJsonAsync(url, body ?? new { }, JsonOptions);

    private static async Task ShouldRefuseAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string? detail = null)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);

        if (detail is not null)
        {
            Text(problem.RootElement, "detail").Should().Be(detail);
        }
    }

    private static int MemberCount(JsonElement organization) =>
        organization.GetProperty("statistics").GetProperty("memberCount").GetInt32();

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
