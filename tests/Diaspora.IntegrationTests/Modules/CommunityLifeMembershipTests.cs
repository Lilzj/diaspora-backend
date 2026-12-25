using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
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
/// Taking back a request to join an organization and answering one, inviting and removing, leaving, coming
/// back, the attendance a membership records, and what its member list tells each reader — over HTTP, and
/// down to the stored row.
/// <para>
/// <b>Until 22 Dec 2026 no member could leave: the route answered 409 every time.</b> The handler
/// changed a membership it had read without tracking, for a permission check, so the save looked for
/// rows that were not there and reported that somebody else had changed them. Nothing here stands in
/// for the repository, because a stand-in hands back the object it was given and passes either way.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeMembershipTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifeMembershipTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Taking a request back ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_who_waits_takes_the_request_back_and_can_ask_again()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");
        var membershipId = await AskAsync(asker, organizationId, "My mother was a member.");

        // There first, or being gone afterwards proves nothing.
        (await ListAsync(owner, organizationId, "Requested")).Should().ContainSingle();
        RequestCount(await ReadAsync(owner, organizationId)).Should().Be(1);
        (await MyOrganizationsAsync(asker)).Should().Contain(organizationId);

        await DataAsync(await TakeBackAsync(asker, organizationId));

        (await ListAsync(owner, organizationId, "Requested")).Should().BeEmpty();
        RequestCount(await ReadAsync(owner, organizationId)).Should().Be(0);
        (await MyOrganizationsAsync(asker)).Should().NotContain(organizationId);
        Text(await ReadAsync(asker, organizationId), "viewerMembershipStatus").Should().BeNull();

        var stored = await StoredAsync(membershipId);

        stored.RequestMessage.Should().BeNull("it was written for whoever would decide, and nobody will");
        stored.History.Select(entry => entry.Status).Should().Equal(
            MembershipStatus.Requested, MembershipStatus.Left);

        (await AskAsync(asker, organizationId)).Should().Be(
            membershipId, "one person keeps one record in one organization");
        RequestCount(await ReadAsync(owner, organizationId)).Should().Be(1);
    }

    /// <summary>
    /// <b>An answer that came first stands.</b> The app shows a request as waiting until it reads the page
    /// again, so anybody can press the button a moment late. Whoever was let in must not be out again.
    /// </summary>
    [Fact]
    public async Task A_request_that_was_answered_cannot_be_taken_back()
    {
        var owner = await PersonAsync();
        var approved = await PersonAsync();
        var declined = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");
        var approvedId = await AskAsync(approved, organizationId);
        var declinedId = await AskAsync(declined, organizationId);

        await DataAsync(await AnswerAsync(owner, organizationId, approvedId, approve: true));
        await DataAsync(await AnswerAsync(owner, organizationId, declinedId, approve: false));

        // The owner never asked. It is not another way out for them either.
        foreach (var person in new[] { approved, declined, owner })
        {
            await ShouldRefuseAsync(
                await TakeBackAsync(person, organizationId),
                HttpStatusCode.Conflict,
                "community-life.membership.request-answered",
                "That request is not waiting for an answer any more.");
        }

        await ShouldFindNoMembershipAsync(await TakeBackAsync(await PersonAsync(), organizationId));

        (await StoredAsync(approvedId)).Status.Should().Be(MembershipStatus.Active);
        (await StoredAsync(declinedId)).Status.Should().Be(MembershipStatus.Rejected);
        MemberCount(await ReadAsync(owner, organizationId)).Should().Be(2);
    }

    /// <summary>Both start from a request that waits, and neither can see what the other has not saved yet.</summary>
    [Fact]
    public async Task A_request_approved_while_it_is_being_taken_back_stays_approved()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");
        var membershipId = await AskAsync(asker, organizationId);
        var id = OrganizationMembershipId.From(membershipId);

        using var scope = Factory.Services.CreateScope();
        var theirs = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var request = await theirs.Set<OrganizationMembership>().SingleAsync(membership => membership.Id == id);

        await DataAsync(await AnswerAsync(owner, organizationId, membershipId, approve: true));

        request.WithdrawRequest(Guid.NewGuid(), DateTimeOffset.UtcNow)
            .IsSuccess.Should().BeTrue("it was waiting when it was read");

        await FluentActions.Awaiting(() => theirs.SaveChangesAsync())
            .Should().ThrowAsync<ConcurrencyConflictException>();

        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Active);
    }

    /// <summary>
    /// A request does not open a private organization, so whoever still waits there cannot see its page. What
    /// they asked is still theirs to take back.
    /// </summary>
    [Fact]
    public async Task A_request_can_be_taken_back_from_an_organization_that_went_private()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");

        await AskAsync(asker, organizationId);
        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}", new { visibility = "Private" }, JsonOptions));

        (await asker.Client.GetAsync($"{Root}/organizations/{organizationId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        await DataAsync(await TakeBackAsync(asker, organizationId));

        (await ListAsync(owner, organizationId, "Requested")).Should().BeEmpty();
    }

    // ── Answering a request ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// Whoever decides reads who is asking, and what they wrote. That is for the people who look after the
    /// members (owner, 24 Dec 2026). The other roles look after something else.
    /// </summary>
    [Fact]
    public async Task Administrators_and_owners_answer_a_request_and_nobody_else_does()
    {
        var owner = await PersonAsync();
        var helper = await PersonAsync();
        var asker = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");
        var helperId = await AskAsync(helper, organizationId);

        await DataAsync(await AnswerAsync(owner, organizationId, helperId, approve: true));

        var requestId = await AskAsync(asker, organizationId);

        foreach (var role in new[] { "Member", "Volunteer", "Moderator", "Organizer" })
        {
            await ChangeRoleAsync(owner, organizationId, helperId, role);

            foreach (var approve in new[] { true, false })
            {
                await ShouldRefuseAsync(
                    await AnswerAsync(helper, organizationId, requestId, approve),
                    HttpStatusCode.Forbidden,
                    "community-life.organization.not-administrator",
                    "Only an administrator of that organization can do that.");
            }
        }

        (await StoredAsync(requestId)).Status.Should().Be(MembershipStatus.Requested);

        await ChangeRoleAsync(owner, organizationId, helperId, "Administrator");
        await DataAsync(await AnswerAsync(helper, organizationId, requestId, approve: true));

        (await StoredAsync(requestId)).Status.Should().Be(MembershipStatus.Active);
    }

    // ── Inviting and removing ───────────────────────────────────────────────────────────────

    /// <summary>The people who answer requests look after who belongs in every other way too.</summary>
    [Fact]
    public async Task Administrators_and_owners_invite_and_remove_members_and_nobody_else_does()
    {
        var owner = await PersonAsync();
        var helper = await PersonAsync();
        var member = await PersonAsync();
        var invited = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var helperId = await JoinAsync(helper, organizationId);
        var memberId = await JoinAsync(member, organizationId);

        foreach (var role in new[] { "Member", "Volunteer", "Moderator", "Organizer" })
        {
            await ChangeRoleAsync(owner, organizationId, helperId, role);

            foreach (var refused in new[]
            {
                await InviteAsync(helper, organizationId, invited),
                await RemoveAsync(helper, organizationId, memberId)
            })
            {
                await ShouldRefuseAsync(
                    refused,
                    HttpStatusCode.Forbidden,
                    "community-life.organization.not-administrator",
                    "Only an administrator of that organization can do that.");
            }
        }

        (await StoredAsync(memberId)).Status.Should().Be(MembershipStatus.Active);
        (await ListAsync(owner, organizationId, "Invited")).Should().BeEmpty();

        await ChangeRoleAsync(owner, organizationId, helperId, "Administrator");
        await DataAsync(await InviteAsync(helper, organizationId, invited));
        await DataAsync(await RemoveAsync(helper, organizationId, memberId));

        (await StoredAsync(memberId)).Status.Should().Be(MembershipStatus.Removed);
        (await ListAsync(owner, organizationId, "Invited")).Should().ContainSingle()
            .Which.GetProperty("memberUserId").GetGuid().Should().Be(invited.Id);
    }

    // ── Leaving ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_member_who_leaves_is_out_and_the_organization_is_one_smaller()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(member, organizationId);

        // In first. A member who never joined would satisfy everything asserted after the departure.
        var before = await ReadAsync(member, organizationId);

        Text(before, "viewerMembershipStatus").Should().Be("Active");
        MemberCount(before).Should().Be(2, "the owner and the member");
        (await MyOrganizationsAsync(member)).Should().Contain(organizationId);

        var left = await LeaveAsync(member, organizationId);

        left.StatusCode.Should().Be(HttpStatusCode.OK, await left.Content.ReadAsStringAsync());

        var after = await ReadAsync(member, organizationId);

        Text(after, "viewerMembershipStatus").Should().BeNull("they no longer belong to it");
        MemberCount(after).Should().Be(1, "only the owner is left");
        (await MyOrganizationsAsync(member)).Should().NotContain(organizationId);

        var stored = await StoredAsync(membershipId);

        stored.Status.Should().Be(MembershipStatus.Left);
        stored.EndedAt.Should().NotBeNull();
        stored.History.Select(entry => entry.Status).Should().Equal(
            [MembershipStatus.Active, MembershipStatus.Left],
            "the record says they joined and then left, once each");
    }

    [Fact]
    public async Task The_owner_is_refused_and_told_what_to_do_first()
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await ShouldRefuseAsync(
            await LeaveAsync(owner, organizationId),
            HttpStatusCode.Conflict,
            "community-life.organization.owner-cannot-leave",
            "Hand the organization to somebody else before leaving it.");

        var read = await ReadAsync(owner, organizationId);

        Text(read, "viewerMembershipStatus").Should().Be("Active", "the refusal changed nothing");
        Text(read, "viewerMembershipRole").Should().Be("Owner");
        MemberCount(read).Should().Be(1);
    }

    [Fact]
    public async Task Somebody_who_does_not_belong_has_nothing_to_leave()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await ShouldFindNoMembershipAsync(await LeaveAsync(stranger, organizationId));

        // The same once they have left: a second departure is not recorded, and does not move the
        // count again.
        var membershipId = await JoinAsync(stranger, organizationId);

        (await LeaveAsync(stranger, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldFindNoMembershipAsync(await LeaveAsync(stranger, organizationId));

        MemberCount(await ReadAsync(owner, organizationId)).Should().Be(1);
        (await StoredAsync(membershipId)).History.Should().HaveCount(2);
    }

    /// <summary>
    /// <b>A removal must not become a departure.</b> Somebody who left may come back on their own and
    /// somebody who was removed may not, so a removed member who could "leave" could walk back in.
    /// </summary>
    [Fact]
    public async Task A_removed_member_cannot_turn_the_removal_into_a_departure()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(member, organizationId);

        await DataAsync(await RemoveAsync(owner, organizationId, membershipId));

        await ShouldFindNoMembershipAsync(await LeaveAsync(member, organizationId));

        (await StoredAsync(membershipId)).Status.Should().Be(MembershipStatus.Removed);
    }

    /// <summary>
    /// A private organization opens only for the people in it, so leaving closes it to them. The
    /// app reads the page again after somebody leaves, and this is the answer it has to expect.
    /// </summary>
    [Fact]
    public async Task An_administrator_who_leaves_a_private_organization_can_no_longer_open_it()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await PromoteAsync(owner, organizationId, await JoinAsync(administrator, organizationId));
        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}", new { visibility = "Private" }, JsonOptions));

        // Open to them first, or being shut out afterwards says nothing about leaving.
        Text(await ReadAsync(administrator, organizationId), "viewerMembershipRole")
            .Should().Be("Administrator");

        (await LeaveAsync(administrator, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);

        await ShouldRefuseAsync(
            await administrator.Client.GetAsync($"{Root}/organizations/{organizationId}"),
            HttpStatusCode.NotFound,
            "community-life.organization.not-found",
            "That organization does not exist, or you cannot see it.");
    }

    // ── Coming back ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>They come back as what the organization admits, not as what they were when they left.</b>
    /// Nobody can stand down a member who has gone, so an administrator who kept the role would walk
    /// back into an open organization with nobody having decided that they should run it.
    /// </summary>
    [Fact]
    public async Task An_administrator_who_leaves_comes_back_as_an_ordinary_member()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);
        var membershipId = await JoinAsync(administrator, organizationId);

        await PromoteAsync(owner, organizationId, membershipId);

        // The power is real first, or losing it proves nothing.
        (await EditAsync(administrator, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);

        var left = await LeaveAsync(administrator, organizationId);

        left.StatusCode.Should().Be(HttpStatusCode.OK, await left.Content.ReadAsStringAsync());

        (await JoinAsync(administrator, organizationId)).Should().Be(
            membershipId, "one person keeps one record in one organization");

        var read = await ReadAsync(administrator, organizationId);

        Text(read, "viewerMembershipRole").Should().Be("Member");
        MemberCount(read).Should().Be(2);
        read.GetProperty("statistics").GetProperty("administratorCount").GetInt32()
            .Should().Be(1, "only the owner runs it now");

        (await EditAsync(administrator, organizationId)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden, "nobody has made them an administrator again");

        var stored = await StoredAsync(membershipId);

        stored.EndedAt.Should().BeNull();
        stored.History.Select(entry => (entry.Status, entry.Role)).Should().Equal(
            (MembershipStatus.Active, MembershipRole.Member),
            (MembershipStatus.Left, MembershipRole.Administrator),
            (MembershipStatus.Active, MembershipRole.Member));
    }

    // ── Attendance ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The same fault as the departure, but silent: the check-in changed a membership nothing was
    /// tracking and never saved it, so every member's record said they had attended nothing.
    /// </summary>
    [Fact]
    public async Task Checking_in_at_an_organizations_event_counts_towards_the_members_record()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var departed = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await JoinAsync(member, organizationId);

        var departedId = await JoinAsync(departed, organizationId);
        var eventId = await EventStartingSoonAsync(owner, organizationId);

        await RespondAsync(member, eventId);
        await RespondAsync(departed, eventId);

        await CheckInAsync(owner, eventId, member);

        var members = await DataAsync(
            await owner.Client.GetAsync($"{Root}/organizations/{organizationId}/members"));

        var attended = members.GetProperty("items").EnumerateArray().ToDictionary(
            item => item.GetProperty("memberUserId").GetGuid(),
            item => item.GetProperty("attendedEventCount").GetInt32());

        attended.Should().BeEquivalentTo(new Dictionary<Guid, int>
        {
            [owner.Id] = 0,
            [member.Id] = 1,
            [departed.Id] = 0
        });

        // Somebody who has left can still come to the event. It is not credited to a membership
        // they no longer hold.
        (await LeaveAsync(departed, organizationId)).StatusCode.Should().Be(HttpStatusCode.OK);
        await CheckInAsync(owner, eventId, departed);

        (await StoredAsync(departedId)).AttendedEventCount.Should().Be(0);
    }

    // ── The member list ─────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The list was identifiers and no names, so an administrator could not tell who was asking to
    /// join (22 Dec 2026).
    /// </summary>
    [Fact]
    public async Task An_administrator_sees_the_name_of_everybody_asking_to_join()
    {
        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var leaving = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");

        // Every account the suite registers has the same name, so without this a list that gave
        // everybody one person's name would pass.
        await RenameAsync(asker, "Kwame Mensah");

        await AskAsync(asker, organizationId);
        await AskAsync(leaving, organizationId);

        (await NamesOnTheListAsync(owner, organizationId, "Requested")).Should().BeEquivalentTo(
            new Dictionary<Guid, string?> { [asker.Id] = "Kwame Mensah", [leaving.Id] = "Amara Okafor" });

        // An account waiting to be deleted is named nowhere. What it asked for still stands.
        await DataAsync(await leaving.Client.PostAsJsonAsync(
            "/api/v1/privacy/deletion",
            new { currentPassword = ValidPassword, confirmation = "DELETE" },
            JsonOptions));

        (await NamesOnTheListAsync(owner, organizationId, "Requested")).Should().BeEquivalentTo(
            new Dictionary<Guid, string?> { [asker.Id] = "Kwame Mensah", [leaving.Id] = null });
    }

    /// <summary>
    /// <b>A new organization keeps its member list to whoever runs it</b> (the owner's decision,
    /// 22 Dec 2026). The list used to start open to every member, and the app never asks about it, so
    /// nobody who registered an organization had chosen that.
    /// </summary>
    [Fact]
    public async Task A_new_organization_keeps_its_member_list_closed_until_its_owner_opens_it()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var outsider = await PersonAsync();

        // Registered as the app does it, with nothing said about the list.
        var organizationId = await OrganizationAsync(owner);

        await JoinAsync(member, organizationId);

        await ShouldRefuseAsync(
            await AskForTheListAsync(member, organizationId, "Active"),
            HttpStatusCode.Forbidden,
            "community-life.membership.list-private",
            "That organization keeps its member list private.");

        (await ListAsync(owner, organizationId, "Active")).Should().HaveCount(2);

        await OpenTheListAsync(owner, organizationId);

        (await ListAsync(member, organizationId, "Active")).Should().HaveCount(2);

        // Open to its members, and still not to anybody else.
        await ShouldRefuseAsync(
            await AskForTheListAsync(outsider, organizationId, "Active"),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-member",
            "You are not a member of that organization.");
    }

    /// <summary>
    /// Every member may read the list once the organization opens it, and an organization anybody may
    /// join admits them at once. With names for them all, a stranger could join to learn who belongs.
    /// </summary>
    [Fact]
    public async Task An_ordinary_member_reading_the_list_is_given_no_names()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await OpenTheListAsync(owner, organizationId);
        await JoinAsync(member, organizationId);

        (await NamesOnTheListAsync(owner, organizationId, "Active")).Should().BeEquivalentTo(
            new Dictionary<Guid, string?> { [owner.Id] = "Amara Okafor", [member.Id] = "Amara Okafor" });

        (await NamesOnTheListAsync(member, organizationId, "Active")).Should().BeEquivalentTo(
            new Dictionary<Guid, string?> { [owner.Id] = null, [member.Id] = null });
    }

    /// <summary>
    /// <b>What somebody writes when they ask to join is for whoever decides.</b> Until 22 Dec 2026
    /// every other member could read it on the list, with when each membership lapses and how often
    /// each person turns up.
    /// </summary>
    [Fact]
    public async Task An_ordinary_member_reads_who_belongs_and_nothing_more_about_them()
    {
        const string Message = "I left my last group after my divorce.";

        var owner = await PersonAsync();
        var asker = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(owner, membershipPolicy: "RequestToJoin");

        await OpenTheListAsync(owner, organizationId);

        // Memberships here lapse after a year, or there would be no date to keep back.
        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}", new { membershipRenewalMonths = 12 }, JsonOptions));

        var askerId = await AskAsync(asker, organizationId, Message);
        var memberId = await AskAsync(member, organizationId);

        Text(await RowAsync(owner, organizationId, asker, "Requested"), "requestMessage")
            .Should().Be(Message, "whoever decides has to be able to read it");

        await DataAsync(await AnswerAsync(owner, organizationId, askerId, approve: true));
        await DataAsync(await AnswerAsync(owner, organizationId, memberId, approve: true));

        // Every one of them is there to be kept back, or being without them proves nothing.
        FilledIn(await RowAsync(owner, organizationId, asker, "Active")).Should().Contain(
            ["displayName", "requestMessage", "renewsAt", "attendedEventCount"]);

        FilledIn(await RowAsync(member, organizationId, asker, "Active")).Should().BeEquivalentTo(
        [
            "membershipId", "organizationId", "memberUserId", "status", "role", "requestedAt",
            "joinedAt", "revision"
        ]);

        // It is still theirs to read.
        var mine = await DataAsync(await asker.Client.GetAsync($"{Root}/memberships/mine"));

        Text(mine.GetProperty("items").EnumerateArray().Single(), "requestMessage").Should().Be(Message);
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

    /// <summary>A published organization owned by the caller, which anybody may join by default.</summary>
    private static async Task<Guid> OrganizationAsync(Person owner, string membershipPolicy = "Open")
    {
        var created = await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations",
            new
            {
                name = $"Test Association {Guid.NewGuid():N}",
                summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London",
                mission = "To look after each other.",
                membershipPolicy
            },
            JsonOptions));

        var organizationId = created.GetProperty("organizationId").GetGuid();

        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/publish", new { }, JsonOptions));

        return organizationId;
    }

    private static async Task<Guid> JoinAsync(Person person, Guid organizationId)
    {
        var joined = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members", new { }, JsonOptions));

        Text(joined, "status").Should().Be("Active", "an open organization admits at once");

        return joined.GetProperty("membershipId").GetGuid();
    }

    /// <summary>Asks to join an organization whose administrators decide.</summary>
    private static async Task<Guid> AskAsync(Person person, Guid organizationId, string? message = null)
    {
        var asked = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members", new { message }, JsonOptions));

        Text(asked, "status").Should().Be("Requested");

        return asked.GetProperty("membershipId").GetGuid();
    }

    private static Task<HttpResponseMessage> AnswerAsync(
        Person person, Guid organizationId, Guid membershipId, bool approve) =>
        person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/decision", new { approve }, JsonOptions);

    private static Task<HttpResponseMessage> InviteAsync(Person person, Guid organizationId, Person invited) =>
        person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/invitations",
            new { memberUserId = invited.Id },
            JsonOptions);

    private static Task<HttpResponseMessage> RemoveAsync(Person person, Guid organizationId, Guid membershipId) =>
        person.Client.DeleteAsync($"{Root}/organizations/{organizationId}/members/{membershipId}");

    private static Task<HttpResponseMessage> TakeBackAsync(Person person, Guid organizationId) =>
        person.Client.DeleteAsync($"{Root}/organizations/{organizationId}/members/me/request");

    private static async Task RenameAsync(Person person, string fullName) =>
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

    /// <summary>Lets every member read who belongs. The list starts closed.</summary>
    private static async Task OpenTheListAsync(Person owner, Guid organizationId) =>
        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}", new { isMembershipPublic = true }, JsonOptions));

    private static Task<HttpResponseMessage> AskForTheListAsync(
        Person reader, Guid organizationId, string status) =>
        reader.Client.GetAsync($"{Root}/organizations/{organizationId}/members?status={status}");

    /// <summary>The rows of the member list in one status, as this reader is given them.</summary>
    private static async Task<IReadOnlyList<JsonElement>> ListAsync(
        Person reader, Guid organizationId, string status)
    {
        var list = await DataAsync(await AskForTheListAsync(reader, organizationId, status));

        return [.. list.GetProperty("items").EnumerateArray()];
    }

    /// <summary>Everybody on the list, by identifier, with the name it gives this reader for them.</summary>
    private static async Task<IReadOnlyDictionary<Guid, string?>> NamesOnTheListAsync(
        Person reader, Guid organizationId, string status) =>
        (await ListAsync(reader, organizationId, status)).ToDictionary(
            item => item.GetProperty("memberUserId").GetGuid(),
            item => Text(item, "displayName"));

    /// <summary>What the list tells this reader about one person.</summary>
    private static async Task<JsonElement> RowAsync(
        Person reader, Guid organizationId, Person about, string status) =>
        (await ListAsync(reader, organizationId, status)).Single(
            item => item.GetProperty("memberUserId").GetGuid() == about.Id);

    /// <summary>The fields of a response that hold something, whether the rest are null or left out.</summary>
    private static IReadOnlyList<string> FilledIn(JsonElement element) =>
    [
        .. element.EnumerateObject()
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .Select(field => field.Name)
    ];

    private static Task<HttpResponseMessage> LeaveAsync(Person person, Guid organizationId) =>
        person.Client.DeleteAsync($"{Root}/organizations/{organizationId}/members/me");

    private static Task PromoteAsync(Person owner, Guid organizationId, Guid membershipId) =>
        ChangeRoleAsync(owner, organizationId, membershipId, "Administrator");

    private static async Task ChangeRoleAsync(
        Person owner, Guid organizationId, Guid membershipId, string role) =>
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role", new { role }, JsonOptions));

    /// <summary>What only an administrator of the organization may do.</summary>
    private static Task<HttpResponseMessage> EditAsync(Person person, Guid organizationId) =>
        person.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}",
            new { summary = "Edited by an administrator." },
            JsonOptions);

    private static async Task<JsonElement> ReadAsync(Person person, Guid organizationId) =>
        await DataAsync(await person.Client.GetAsync($"{Root}/organizations/{organizationId}"));

    /// <summary>The organizations on the person's own list, which is what the app shows them.</summary>
    private static async Task<IReadOnlyList<Guid>> MyOrganizationsAsync(Person person)
    {
        var mine = await DataAsync(await person.Client.GetAsync($"{Root}/memberships/mine"));

        return
        [
            .. mine.GetProperty("items").EnumerateArray()
                .Select(item => item.GetProperty("organizationId").GetGuid())
        ];
    }

    /// <summary>An event for the organization whose door is already open: it opens an hour early.</summary>
    private static async Task<Guid> EventStartingSoonAsync(Person organizer, Guid organizationId)
    {
        var starts = DateTimeOffset.UtcNow.AddMinutes(30);

        var created = await DataAsync(await organizer.Client.PostAsJsonAsync(
            $"{Root}/events",
            new
            {
                title = $"Test Gathering {Guid.NewGuid():N}",
                summary = "An event created by the integration suite.",
                categoryKey = "community-meeting",
                organizationId,
                startsAt = starts,
                endsAt = starts.AddHours(3),
                countryCode = "GB",
                cityName = "London",
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
                requiresRsvp = true
            },
            JsonOptions));

        var eventId = created.GetProperty("eventId").GetGuid();

        await DataAsync(await organizer.Client.PostAsJsonAsync(
            $"{Root}/events/{eventId}/publish", new { }, JsonOptions));

        return eventId;
    }

    private static async Task RespondAsync(Person person, Guid eventId) =>
        await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Root}/events/{eventId}/rsvp", new { status = "Going", partySize = 1 }, JsonOptions));

    private static async Task CheckInAsync(Person organizer, Guid eventId, Person attendee)
    {
        var arrived = await DataAsync(await organizer.Client.PostAsJsonAsync(
            $"{Root}/events/{eventId}/check-ins",
            new { attendeeUserId = attendee.Id, method = "Manual" },
            JsonOptions));

        Text(arrived, "status").Should().Be("CheckedIn");
    }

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

    private static Task ShouldFindNoMembershipAsync(HttpResponseMessage response) =>
        ShouldRefuseAsync(
            response,
            HttpStatusCode.NotFound,
            "community-life.membership.not-found",
            "That membership does not exist.");

    private static async Task ShouldRefuseAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string detail)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);
        Text(problem.RootElement, "detail").Should().Be(detail);
    }

    private static int MemberCount(JsonElement organization) =>
        organization.GetProperty("statistics").GetProperty("memberCount").GetInt32();

    /// <summary>How many requests wait, which only an administrator is told.</summary>
    private static int RequestCount(JsonElement organization) =>
        organization.GetProperty("statistics").GetProperty("pendingRequestCount").GetInt32();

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
