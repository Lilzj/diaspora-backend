using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Private invitation links, over HTTP and down to the stored row (owner's decision, 22 Dec 2026).
/// <para>
/// An administrator sends the link themselves. It lets one person in, once, for a week, and only ever as an
/// ordinary member. <see cref="OrganizationInvitationLinkRaceTests"/> has the half of "once" that only
/// PostgreSQL can show.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class OrganizationInvitationLinkTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public OrganizationInvitationLinkTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Opening one ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Whoever_opens_a_link_is_invited_and_decides_for_themselves()
    {
        var owner = await PersonAsync();
        var newcomer = await NewcomerAsync();
        var organization = await OrganizationAsync(owner, "InviteOnly");

        var made = await MakeAsync(owner, organization.Id, "  Kofi, from the choir ");

        made.Code.Should().MatchRegex("^[0-9a-f]{32}$", "a chat app may drop any other character from the end of a link");
        Text(made.Answer, "label").Should().Be("Kofi, from the choir");
        made.Answer.GetProperty("expiresAt").GetDateTimeOffset().Should()
            .BeCloseTo(DateTimeOffset.UtcNow.AddDays(7), TimeSpan.FromMinutes(1));

        var opened = await DataAsync(await OpenAsync(newcomer, made.Code));

        Text(opened, "status").Should().Be("Invited", "opening it is not joining");
        Text(opened, "role").Should().Be("Member");
        opened.GetProperty("organizationId").GetGuid().Should().Be(organization.Id);
        (await MemberCountAsync(owner, organization.Id)).Should().Be(1, "only the owner belongs to it yet");

        var membershipId = opened.GetProperty("membershipId").GetGuid();

        Text(await DataAsync(await AnswerAsync(newcomer, organization.Id, membershipId, accept: true)), "status")
            .Should().Be("Active");
        (await MemberCountAsync(owner, organization.Id)).Should().Be(2);

        // The same link again, for whoever taps it twice.
        Text(await DataAsync(await OpenAsync(newcomer, made.Code)), "status").Should().Be("Active");
    }

    /// <summary>
    /// The journey a private organization depends on: nobody can find it, and whoever opens a link can read
    /// what they are asked to join before they answer.
    /// </summary>
    [Fact]
    public async Task A_link_opens_the_page_of_a_private_organization()
    {
        var owner = await PersonAsync();
        var newcomer = await NewcomerAsync();
        var organization = await OrganizationAsync(owner);
        var page = $"{Root}/organizations/{organization.Id}";

        await DataAsync(await owner.Client.PatchAsJsonAsync(page, new { visibility = "Private" }, JsonOptions));
        (await newcomer.Client.GetAsync(page)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var membershipId = await InvitedByLinkAsync(owner, newcomer, organization.Id);

        Text(await DataAsync(await newcomer.Client.GetAsync(page)), "name").Should().Be(organization.Name);

        await DataAsync(await AnswerAsync(newcomer, organization.Id, membershipId, accept: true));
        Text(await DataAsync(await newcomer.Client.GetAsync(page)), "name").Should().Be(organization.Name);
    }

    [Fact]
    public async Task It_works_once()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id);
        var second = await NewcomerAsync();

        await DataAsync(await OpenAsync(await NewcomerAsync(), link.Code));

        await ShouldRefuseAsync(
            await OpenAsync(second, link.Code),
            HttpStatusCode.Conflict,
            "community-life.invitation.used",
            "That invitation has already been used. Ask for a new one.",
            organization);

        (await MineAsync(second)).Should().BeEmpty();
    }

    /// <summary>An administrator who tries the link they are about to send does not spend it.</summary>
    [Fact]
    public async Task Opening_it_as_a_member_leaves_it_for_the_person_it_is_for()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id);

        var own = await DataAsync(await OpenAsync(owner, link.Code));

        Text(own, "status").Should().Be("Active");
        Text(own, "role").Should().Be("Owner", "nothing about them changed");

        Text(await DataAsync(await OpenAsync(await NewcomerAsync(), link.Code)), "status").Should().Be("Invited");
    }

    [Fact]
    public async Task A_link_that_has_ended_says_why_and_not_whose_it_was()
    {
        var owner = await PersonAsync();
        var stranger = await NewcomerAsync();
        var organization = await OrganizationAsync(owner);

        var cancelled = await MakeAsync(owner, organization.Id);
        await DataAsync(await CancelAsync(owner, organization.Id, cancelled.Id));

        await ShouldRefuseAsync(
            await OpenAsync(stranger, cancelled.Code),
            HttpStatusCode.Conflict,
            "community-life.invitation.cancelled",
            "That invitation is no longer open. Ask for a new one.",
            organization);

        var expired = await MakeAsync(owner, organization.Id);
        await ChangeAsync(expired.Id, link => link.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1));

        await ShouldRefuseAsync(
            await OpenAsync(stranger, expired.Code),
            HttpStatusCode.Conflict,
            "community-life.invitation.expired",
            "That invitation has run out. Ask for a new one.",
            organization);

        foreach (var wrong in new[] { new string('0', 32), "not a code", expired.Code[..^1], "" })
        {
            await ShouldRefuseAsync(
                await OpenAsync(stranger, wrong),
                HttpStatusCode.NotFound,
                "community-life.invitation.not-found",
                "We could not find that invitation. Open the whole link you were sent.",
                organization);
        }

        (await MineAsync(stranger)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_link_opens_nothing_once_whoever_made_it_stops_running_the_organization()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(administrator, organization.Id);

        await RoleAsync(owner, organization.Id, membershipId, "Administrator");
        var theirs = await MakeAsync(administrator, organization.Id);
        (await OpenLinksAsync(owner, organization.Id)).Should().ContainSingle();

        await RoleAsync(owner, organization.Id, membershipId, "Member");

        await ShouldRefuseAsync(
            await OpenAsync(await NewcomerAsync(), theirs.Code),
            HttpStatusCode.Conflict,
            "community-life.invitation.cancelled",
            "That invitation is no longer open. Ask for a new one.",
            organization);

        (await OpenLinksAsync(owner, organization.Id)).Should().BeEmpty("it is not listed as if it worked");
    }

    // ── Somebody the organization has a record of ───────────────────────────────────────────

    [Fact]
    public async Task Somebody_who_had_already_asked_is_let_in_at_once()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");

        Text(await DataAsync(await JoinRequestAsync(asker, organization.Id)), "status").Should().Be("Requested");

        var link = await MakeAsync(owner, organization.Id);

        Text(await DataAsync(await OpenAsync(asker, link.Code)), "status").Should().Be(
            "Active", "they have said yes, and so has an administrator");
    }

    [Fact]
    public async Task Somebody_who_left_as_an_administrator_is_invited_back_as_a_member()
    {
        var owner = await PersonAsync();
        var former = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(former, organization.Id);

        await RoleAsync(owner, organization.Id, membershipId, "Administrator");
        await DataAsync(await former.Client.DeleteAsync($"{Root}/organizations/{organization.Id}/members/me"));

        var opened = await DataAsync(await OpenAsync(former, (await MakeAsync(owner, organization.Id)).Code));

        Text(opened, "status").Should().Be("Invited");
        Text(opened, "role").Should().Be("Member", "a link only ever makes ordinary members");
    }

    [Fact]
    public async Task Somebody_who_was_removed_stays_out_and_does_not_use_it_up()
    {
        var owner = await PersonAsync();
        var removed = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(removed, organization.Id);

        await DataAsync(await owner.Client.DeleteAsync(
            $"{Root}/organizations/{organization.Id}/members/{membershipId}"));

        var link = await MakeAsync(owner, organization.Id);

        await ShouldRefuseAsync(
            await OpenAsync(removed, link.Code),
            HttpStatusCode.Forbidden,
            "community-life.membership.removed",
            "An administrator removed you from that organization.",
            organization);

        Text(await DataAsync(await OpenAsync(await NewcomerAsync(), link.Code)), "status").Should().Be("Invited");
    }

    // ── Who makes them, and when ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Moderator")]
    [InlineData("Member")]
    [InlineData(null)]
    public async Task Only_an_administrator_makes_reads_or_cancels_one(string? role)
    {
        var owner = await PersonAsync();
        var other = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id);

        if (role is not null)
        {
            await RoleAsync(owner, organization.Id, await JoinAsync(other, organization.Id), role);
        }

        foreach (var attempt in new[]
                 {
                     await MakeRequestAsync(other, organization.Id),
                     await other.Client.GetAsync(LinksOf(organization.Id)),
                     await CancelAsync(other, organization.Id, link.Id)
                 })
        {
            await ShouldBeForAdministratorsAsync(attempt, isMember: role is not null);
        }

        (await OpenLinksAsync(owner, organization.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task Nobody_is_invited_by_link_or_by_name_before_the_organization_is_published()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner, publish: false);

        await ShouldNotInviteAsync(
            owner,
            organization,
            "community-life.invitation.needs-publishing",
            "Publish your organization before you invite people.");
    }

    [Fact]
    public async Task Nor_while_it_is_closed_to_new_members()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner, "Closed");

        await ShouldNotInviteAsync(
            owner,
            organization,
            "community-life.invitation.closed",
            "Your organization is closed to new members. Change who can join before you invite people.");
    }

    [Fact]
    public async Task Fifty_people_a_day_by_link_and_by_name_together()
    {
        const string Words = "An organization can invite 50 people in a day. Try again tomorrow.";

        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);

        // Fifty from the day before count for nothing.
        await SeedLinksAsync(owner, organization.Id, 50);
        await Factory.ReadAsync(db => db.Set<OrganizationInvitationLink>()
            .Where(link => link.OrganizationId == OrganizationId.From(organization.Id))
            .ExecuteUpdateAsync(row => row.SetProperty(link => link.CreatedAt, DateTimeOffset.UtcNow.AddHours(-25))));

        await SeedLinksAsync(owner, organization.Id, 47);

        // One by name; and one by a link, who is one person and not two.
        await DataAsync(await InviteByNameAsync(owner, organization.Id, await PersonAsync()));
        await DataAsync(await OpenAsync(await NewcomerAsync(), (await MakeAsync(owner, organization.Id)).Code));

        var fiftieth = await MakeAsync(owner, organization.Id);

        await ShouldNotInviteAsync(owner, organization, "community-life.invitation.too-many", Words);

        // Cancelling does not give the place back, or the number would stop nobody.
        await DataAsync(await CancelAsync(owner, organization.Id, fiftieth.Id));
        await ShouldNotInviteAsync(owner, organization, "community-life.invitation.too-many", Words);
    }

    // ── What an administrator is shown ──────────────────────────────────────────────────────

    [Fact]
    public async Task The_code_is_answered_once_and_stored_nowhere()
    {
        var owner = await PersonAsync("Ama Mensah");
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id, "Kofi");

        var listed = (await OpenLinksAsync(owner, organization.Id)).Should().ContainSingle().Subject;

        listed.GetProperty("linkId").GetGuid().Should().Be(link.Id);
        Text(listed, "label").Should().Be("Kofi");
        Text(listed, "createdByName").Should().Be("Ama Mensah");
        Text(listed, "code").Should().BeNull();
        listed.GetRawText().Should().NotContain(link.Code);

        (await Factory.ReadAsync(db => db.Set<OrganizationInvitationLink>().AsNoTracking()
                .SingleAsync(row => row.Id == OrganizationInvitationLinkId.From(link.Id))))
            .CodeHash.Should().HaveLength(64).And.NotContain(link.Code);
    }

    [Fact]
    public async Task The_list_holds_what_somebody_could_still_open_newest_first()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);

        var older = await MakeAsync(owner, organization.Id);
        var used = await MakeAsync(owner, organization.Id);
        var cancelled = await MakeAsync(owner, organization.Id);
        var expired = await MakeAsync(owner, organization.Id);
        var newer = await MakeAsync(owner, organization.Id);
        await MakeAsync(owner, (await OrganizationAsync(owner)).Id);

        await DataAsync(await OpenAsync(await NewcomerAsync(), used.Code));
        await DataAsync(await CancelAsync(owner, organization.Id, cancelled.Id));
        await ChangeAsync(expired.Id, link => link.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1));

        (await OpenLinksAsync(owner, organization.Id)).Select(link => link.GetProperty("linkId").GetGuid())
            .Should().Equal(newer.Id, older.Id);
    }

    [Fact]
    public async Task Cancelling_is_refused_once_it_has_been_opened_and_can_be_repeated_before()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id);
        var opened = await MakeAsync(owner, organization.Id);

        await DataAsync(await CancelAsync(owner, organization.Id, link.Id));
        await DataAsync(await CancelAsync(owner, organization.Id, link.Id));

        await DataAsync(await OpenAsync(await NewcomerAsync(), opened.Code));

        await ShouldRefuseAsync(
            await CancelAsync(owner, organization.Id, opened.Id),
            HttpStatusCode.Conflict,
            "community-life.invitation.link-opened",
            "Somebody has already opened that link, so it cannot be cancelled.");

        // An administrator of one organization reaches no other's.
        await ShouldRefuseAsync(
            await CancelAsync(owner, (await OrganizationAsync(owner)).Id, opened.Id),
            HttpStatusCode.NotFound,
            "community-life.invitation.link-not-found",
            "That link does not exist any more.");
    }

    // ── Taking an invitation back ───────────────────────────────────────────────────────────

    [Fact]
    public async Task An_invitation_can_be_taken_back_until_it_is_answered()
    {
        var owner = await PersonAsync();
        var wrongPerson = await NewcomerAsync();
        var organization = await OrganizationAsync(owner, "InviteOnly");
        var membershipId = await InvitedByLinkAsync(owner, wrongPerson, organization.Id);

        var taken = await DataAsync(await WithdrawAsync(owner, organization.Id, membershipId));

        Text(taken, "status").Should().Be("Rejected");

        await ShouldRefuseAsync(
            await AnswerAsync(wrongPerson, organization.Id, membershipId, accept: true),
            HttpStatusCode.Conflict,
            "community-life.membership.not-pending",
            "That membership is not waiting on a decision.");

        // A mistake can be put right: they are invited again, and accept.
        (await InvitedByLinkAsync(owner, wrongPerson, organization.Id)).Should().Be(membershipId, "one record each");
        await DataAsync(await AnswerAsync(wrongPerson, organization.Id, membershipId, accept: true));

        await ShouldRefuseAsync(
            await WithdrawAsync(owner, organization.Id, membershipId),
            HttpStatusCode.Conflict,
            "community-life.invitation.answered",
            "That invitation is not waiting for an answer any more.");
    }

    [Fact]
    public async Task Taking_an_invitation_back_is_not_a_way_to_decline_a_request_unseen()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");
        var membershipId = (await DataAsync(await JoinRequestAsync(asker, organization.Id)))
            .GetProperty("membershipId").GetGuid();

        await ShouldRefuseAsync(
            await WithdrawAsync(owner, organization.Id, membershipId),
            HttpStatusCode.Conflict,
            "community-life.invitation.answered",
            "That invitation is not waiting for an answer any more.");

        await ShouldBeForAdministratorsAsync(
            await WithdrawAsync(asker, organization.Id, membershipId), isMember: false);
    }

    // ── How long it is kept, and for whom ───────────────────────────────────────────────────

    [Fact]
    public async Task A_link_is_deleted_a_month_after_it_ended()
    {
        var owner = await PersonAsync();
        var organization = await OrganizationAsync(owner);
        var old = await MakeAsync(owner, organization.Id);
        var recent = await MakeAsync(owner, organization.Id);

        await ChangeAsync(old.Id, link => link.ExpiresAt, DateTimeOffset.UtcNow.AddDays(-31));
        await ChangeAsync(recent.Id, link => link.ExpiresAt, DateTimeOffset.UtcNow.AddDays(-29));

        await Factory.Services.GetServices<IHostedService>().OfType<CommunityLifeMembershipSweep>().Single()
            .SweepAsync();

        (await StoredAsync(organization.Id)).Should().Equal(recent.Id);
    }

    [Fact]
    public async Task Links_go_with_the_account_that_made_or_opened_them_and_the_invitation_stays()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var guest = await NewcomerAsync();
        var organization = await OrganizationAsync(owner);

        await RoleAsync(owner, organization.Id, await JoinAsync(administrator, organization.Id), "Administrator");

        // The administrator made two, one of which let the guest in, and the owner made one.
        await MakeAsync(administrator, organization.Id);
        var membershipId = await InvitedByLinkAsync(administrator, guest, organization.Id);
        var owners = await MakeAsync(owner, organization.Id);

        (await Factory.EraseModuleAsync("CommunityLife", administrator.Id))
            .Outcome("invitation links to organisations").Should().Be((ErasureOutcome.Deleted, 2));

        (await StoredAsync(organization.Id)).Should().Equal(owners.Id);
        Text(await DataAsync(await AnswerAsync(guest, organization.Id, membershipId, accept: true)), "status")
            .Should().Be("Active");

        // And the one somebody opened, with them.
        var opener = await NewcomerAsync();
        await DataAsync(await OpenAsync(opener, owners.Code));

        (await Factory.EraseModuleAsync("CommunityLife", opener.Id))
            .Outcome("invitation links to organisations").Should().Be((ErasureOutcome.Deleted, 1));
        (await StoredAsync(organization.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_download_holds_the_links_somebody_made_and_not_who_opened_them()
    {
        var owner = await PersonAsync();
        var guest = await NewcomerAsync();
        var organization = await OrganizationAsync(owner);
        var link = await MakeAsync(owner, organization.Id, "Kofi, from the choir");

        await DataAsync(await OpenAsync(guest, link.Code));

        var sections = await Factory.ExportModuleAsync("CommunityLife", owner.Id);
        var record = sections.Records("invitation links to organisations").Should().ContainSingle().Subject;

        record["organisation"].Should().Be(organization.Name);
        record["label"].Should().Be("Kofi, from the choir");
        record["openedAt"].Should().NotBeNull();
        sections.AllValues().Should().NotContain(guest.Id.ToString());

        (await Factory.ExportModuleAsync("CommunityLife", guest.Id))
            .Records("invitation links to organisations").Should().BeEmpty("they made none");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record Body(Guid Id, string Name);

    private sealed record Link(Guid Id, string Code, JsonElement Answer);

    private async Task<Person> PersonAsync(string? fullName = null)
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        var person = SignedIn(auth.User.Id, auth.Tokens.AccessToken);

        if (fullName is not null)
        {
            await DataAsync(await person.Client.PutAsJsonAsync(
                "/api/v1/auth/profile",
                new
                {
                    fullName,
                    nationality = "NG",
                    countryOfResidence = "CA",
                    preferredLanguage = "en",
                    preferredTimeZone = "UTC"
                },
                JsonOptions));
        }

        return person;
    }

    /// <summary>
    /// Somebody who has just registered and confirmed their phone, and nothing more: who most links are
    /// opened by, and as much as opening one may ask for.
    /// </summary>
    private async Task<Person> NewcomerAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        return SignedIn(auth.User.Id, auth.Tokens.AccessToken);
    }

    private Person SignedIn(Guid id, string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new Person(id, client);
    }

    private static async Task<Body> OrganizationAsync(
        Person owner, string membershipPolicy = "Open", bool publish = true)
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
                membershipPolicy
            },
            JsonOptions));

        var id = created.GetProperty("organizationId").GetGuid();

        if (publish)
        {
            await DataAsync(await owner.Client.PostAsJsonAsync(
                $"{Root}/organizations/{id}/publish", new { }, JsonOptions));
        }

        return new Body(id, name);
    }

    private static string LinksOf(Guid organizationId) => $"{Root}/organizations/{organizationId}/invitation-links";

    private static Task<HttpResponseMessage> MakeRequestAsync(Person person, Guid organizationId, string? label = null) =>
        person.Client.PostAsJsonAsync(LinksOf(organizationId), new { label }, JsonOptions);

    private static async Task<Link> MakeAsync(Person administrator, Guid organizationId, string? label = null)
    {
        var response = await MakeRequestAsync(administrator, organizationId, label);
        var made = await DataAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        return new Link(made.GetProperty("linkId").GetGuid(), Text(made, "code")!, made);
    }

    private static Task<HttpResponseMessage> OpenAsync(Person person, string code) =>
        person.Client.PostAsJsonAsync($"{Root}/invitation-links/open", new { code }, JsonOptions);

    private static Task<HttpResponseMessage> CancelAsync(Person person, Guid organizationId, Guid linkId) =>
        person.Client.DeleteAsync($"{LinksOf(organizationId)}/{linkId}");

    private static async Task<IReadOnlyList<JsonElement>> OpenLinksAsync(Person administrator, Guid organizationId) =>
        [.. (await DataAsync(await administrator.Client.GetAsync(LinksOf(organizationId))))
            .GetProperty("items").EnumerateArray()];

    /// <summary>A link made and opened: the invitation it left, waiting for an answer.</summary>
    private static async Task<Guid> InvitedByLinkAsync(Person administrator, Person person, Guid organizationId)
    {
        var opened = await DataAsync(
            await OpenAsync(person, (await MakeAsync(administrator, organizationId)).Code));

        Text(opened, "status").Should().Be("Invited");

        return opened.GetProperty("membershipId").GetGuid();
    }

    private static Task<HttpResponseMessage> InviteByNameAsync(Person person, Guid organizationId, Person invited) =>
        person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/invitations",
            new { memberUserId = invited.Id, role = "Member" },
            JsonOptions);

    private static Task<HttpResponseMessage> WithdrawAsync(Person person, Guid organizationId, Guid membershipId) =>
        person.Client.DeleteAsync($"{Root}/organizations/{organizationId}/members/{membershipId}/invitation");

    private static Task<HttpResponseMessage> AnswerAsync(
        Person person, Guid organizationId, Guid membershipId, bool accept) =>
        person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/decision",
            new { approve = accept },
            JsonOptions);

    private static Task<HttpResponseMessage> JoinRequestAsync(Person person, Guid organizationId) =>
        person.Client.PostAsJsonAsync($"{Root}/organizations/{organizationId}/members", new { }, JsonOptions);

    private static async Task<Guid> JoinAsync(Person person, Guid organizationId)
    {
        var joined = await DataAsync(await JoinRequestAsync(person, organizationId));

        Text(joined, "status").Should().Be("Active", "an open organization admits at once");

        return joined.GetProperty("membershipId").GetGuid();
    }

    private static async Task RoleAsync(Person owner, Guid organizationId, Guid membershipId, string role) =>
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role", new { role }, JsonOptions));

    private static async Task<int> MemberCountAsync(Person person, Guid organizationId) =>
        (await DataAsync(await person.Client.GetAsync($"{Root}/organizations/{organizationId}")))
            .GetProperty("statistics").GetProperty("memberCount").GetInt32();

    private static async Task<IReadOnlyList<JsonElement>> MineAsync(Person person) =>
        [.. (await DataAsync(await person.Client.GetAsync($"{Root}/memberships/mine")))
            .GetProperty("items").EnumerateArray()];

    /// <summary>Links as they are made, straight into the database.</summary>
    private Task<int> SeedLinksAsync(Person administrator, Guid organizationId, int count) =>
        Factory.ReadAsync(async db =>
        {
            db.Set<OrganizationInvitationLink>().AddRange(Enumerable.Range(0, count).Select(_ =>
                OrganizationInvitationLink.Create(
                    OrganizationInvitationLinkId.New(),
                    OrganizationId.From(organizationId),
                    InvitationCode.Generate(),
                    UserId.From(administrator.Id),
                    label: null,
                    DateTimeOffset.UtcNow,
                    TimeSpan.FromDays(7))));

            return await db.SaveChangesAsync();
        });

    /// <summary>Moves a date on a stored link, because the host's clock is the real one.</summary>
    private Task<int> ChangeAsync(
        Guid linkId,
        System.Linq.Expressions.Expression<Func<OrganizationInvitationLink, DateTimeOffset>> date,
        DateTimeOffset value) =>
        Factory.ReadAsync(async db =>
        {
            var link = await db.Set<OrganizationInvitationLink>()
                .SingleAsync(row => row.Id == OrganizationInvitationLinkId.From(linkId));

            db.Entry(link).Property(date).CurrentValue = value;

            return await db.SaveChangesAsync();
        });

    private Task<List<Guid>> StoredAsync(Guid organizationId) =>
        Factory.ReadAsync(async db => (await db.Set<OrganizationInvitationLink>().AsNoTracking()
                .Where(link => link.OrganizationId == OrganizationId.From(organizationId))
                .ToListAsync())
            .ConvertAll(link => link.Id.Value));

    /// <summary>Neither way of inviting works, and both say the same.</summary>
    private async Task ShouldNotInviteAsync(Person administrator, Body organization, string code, string detail)
    {
        await ShouldRefuseAsync(
            await MakeRequestAsync(administrator, organization.Id), HttpStatusCode.Conflict, code, detail);

        await ShouldRefuseAsync(
            await InviteByNameAsync(administrator, organization.Id, await PersonAsync()),
            HttpStatusCode.Conflict,
            code,
            detail);
    }

    private static Task ShouldBeForAdministratorsAsync(HttpResponseMessage response, bool isMember) =>
        isMember
            ? ShouldRefuseAsync(
                response,
                HttpStatusCode.Forbidden,
                "community-life.organization.not-administrator",
                "Only an administrator of that organization can do that.")
            : ShouldRefuseAsync(
                response,
                HttpStatusCode.Forbidden,
                "community-life.organization.not-member",
                "You are not a member of that organization.");

    private static async Task ShouldRefuseAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string detail, Body? unnamed = null)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);
        Text(problem.RootElement, "detail").Should().Be(detail);

        if (unnamed is not null)
        {
            body.Should().NotContain(unnamed.Name).And.NotContain(unnamed.Id.ToString());
        }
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
