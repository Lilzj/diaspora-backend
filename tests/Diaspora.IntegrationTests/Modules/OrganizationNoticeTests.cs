using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Asking to join an organization, being let in, being declined, being invited and being given a bigger role:
/// what each person finds in their inbox — over HTTP, through the outbox and the seeded rules.
/// <para>
/// <b>Until 22 Dec 2026 nobody was told of any of these.</b> A request waited until an administrator
/// happened to open the list, and the person invited until they happened to open the page.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class OrganizationNoticeTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    private const string SomebodyAsked = "Somebody wants to join";
    private const string RequestApproved = "Your request was approved";
    private const string RequestDeclined = "Your request was declined";
    private const string Invitation = "You are invited to join";
    private const string NewRole = "You have a new role";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public OrganizationNoticeTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// The first person to wait is always told about. While somebody waits, nobody is told twice in a day,
    /// and once the list is empty the next request is news again.
    /// </summary>
    [Fact]
    public async Task A_request_reaches_whoever_can_answer_it_and_once_while_somebody_waits()
    {
        var owner = await PersonAsync();
        var administrator = await PersonAsync();
        var moderator = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");

        await AnswerAsync(owner, organization, await AskAsync(administrator, organization), new { approve = true });
        await ChangeRoleAsync(owner, organization, administrator, "Administrator");

        // The administrator's own request was the first the owner heard of.
        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().ContainSingle()
            .Which.Should().Be(new Notice(
                $"{organization.Name} has a request to answer.",
                $"/community-life/org/members/{organization.Id}"));

        // Answered, so the next one is told as well, and now to two people.
        await AnswerAsync(owner, organization, await AskAsync(moderator, organization), new { approve = true });
        await ChangeRoleAsync(owner, organization, moderator, "Moderator");

        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().HaveCount(2);
        (await NoticesAsync(administrator, organization, SomebodyAsked)).Should().ContainSingle();

        // Two people ask, and nobody answers.
        var waiting = await PersonAsync();
        await AskAsync(waiting, organization);
        await AskAsync(await PersonAsync(), organization);

        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().HaveCount(3);
        (await NoticesAsync(administrator, organization, SomebodyAsked)).Should().HaveCount(2);

        // A moderator looks after what people post. Who is let in is not theirs to decide.
        (await NoticesAsync(moderator, organization, SomebodyAsked)).Should().BeEmpty();
        (await NoticesAsync(waiting, organization, SomebodyAsked)).Should().BeEmpty();
    }

    /// <summary>
    /// The first person to wait is always told about, so somebody who took a request back and asked again could
    /// otherwise have everybody who runs the place told over and over (owner, 24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task Somebody_who_takes_a_request_back_and_asks_again_is_told_about_once()
    {
        var owner = await PersonAsync();
        var person = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");

        await AskAsync(person, organization);

        foreach (var _ in Enumerable.Range(0, 2))
        {
            await TakeBackAsync(person, organization);
            await AskAsync(person, organization);
        }

        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().ContainSingle();

        // Gone from the list again, and somebody else asks.
        await TakeBackAsync(person, organization);
        await AskAsync(await PersonAsync(), organization);

        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().HaveCount(2, "somebody else is news");
        (await TitlesAsync(person, organization)).Should().BeEmpty("they know what they did");
    }

    /// <summary>
    /// The others each did something themselves, and saw it happen on the screen they did it on (owner,
    /// 24 Dec 2026).
    /// </summary>
    [Fact]
    public async Task Only_somebody_whose_request_was_approved_is_told_that_it_was()
    {
        var owner = await PersonAsync();
        var asked = await PersonAsync();
        var sentALink = await PersonAsync();
        var invited = await PersonAsync();
        var walkedIn = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");
        var open = await OrganizationAsync(owner, "Open");

        await AnswerAsync(owner, organization, await AskAsync(asked, organization), new { approve = true });

        // Still waiting when an administrator's private link reaches them. That is a yes as well.
        await AskAsync(sentALink, organization);
        await UseLinkAsync(sentALink, owner, organization);

        await AnswerAsync(
            invited, organization, await InviteAsync(owner, organization, invited, "Member"), new { approve = true });

        await DataAsync(await walkedIn.Client.PostAsJsonAsync(
            $"{Root}/organizations/{open.Id}/members", new { }, JsonOptions));

        foreach (var person in new[] { asked, sentALink })
        {
            (await NoticesAsync(person, organization, RequestApproved)).Should().Equal(new Notice(
                $"{organization.Name} approved your request to join. You are now a member.",
                $"/community-life/org/{organization.Id}"));
        }

        (await TitlesAsync(invited, organization)).Should().Equal(Invitation);
        (await TitlesAsync(walkedIn, open)).Should().BeEmpty();
        (await TitlesAsync(owner, open)).Should().BeEmpty("they founded it");
    }

    [Fact]
    public async Task Somebody_declined_is_told_and_reads_the_reason_only_if_it_was_meant_for_them()
    {
        var owner = await PersonAsync();
        var person = await PersonAsync();
        var organization = await OrganizationAsync(owner, "RequestToJoin");

        // What an app from before this day sends. It told whoever wrote the reason that it would stay
        // with the request.
        await AnswerAsync(
            owner,
            organization,
            await AskAsync(person, organization),
            new { approve = false, reason = "He owes the treasurer money." });

        (await NoticesAsync(person, organization, RequestDeclined)).Should().ContainSingle()
            .Which.Should().Be(new Notice(
                $"{organization.Name} declined your request to join. You can ask again.",
                $"/community-life/org/{organization.Id}"));

        // They ask again, and are declined again, and this time are told why.
        await AnswerAsync(
            owner,
            organization,
            await AskAsync(person, organization),
            new { approve = false, reason = "We are full until March.", shareReason = true });

        (await NoticesAsync(person, organization, RequestDeclined)).Select(notice => notice.Body)
            .Should().BeEquivalentTo(
                $"{organization.Name} declined your request to join. You can ask again.",
                $"{organization.Name} declined your request to join. They wrote: “We are full until March”. "
                + "You can ask again.");

        (await NoticesAsync(owner, organization, RequestDeclined)).Should().BeEmpty("they made the decision");
        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().HaveCount(
            2, "nothing else says that the same person is waiting again");
    }

    [Fact]
    public async Task An_invitation_is_told_once_and_only_by_an_organization_that_is_running()
    {
        var owner = await PersonAsync();
        var person = await PersonAsync();
        var organization = await OrganizationAsync(owner, "InviteOnly", publish: false);

        // A draft cannot invite anybody, so nobody is told.
        (await owner.Client.PostAsJsonAsync(
                $"{Root}/organizations/{organization.Id}/members/invitations",
                new { memberUserId = person.Id, role = "Moderator" },
                JsonOptions))
            .StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await NoticesAsync(person, organization, Invitation)).Should().BeEmpty();

        await PublishAsync(owner, organization);

        var membershipId = await InviteAsync(owner, organization, person, "Volunteer");

        (await NoticesAsync(person, organization, Invitation)).Should().ContainSingle()
            .Which.Should().Be(new Notice(
                $"{organization.Name} has invited you to join as a volunteer. You can accept or decline.",
                $"/community-life/org/{organization.Id}"));

        // They say no, and are asked again the same day.
        await AnswerAsync(person, organization, membershipId, new { approve = false });
        await InviteAsync(owner, organization, person, "Organizer");

        (await NoticesAsync(person, organization, Invitation)).Should().ContainSingle();
        (await NoticesAsync(person, organization, RequestDeclined)).Should().BeEmpty("they declined, and know it");
        (await NoticesAsync(owner, organization, SomebodyAsked)).Should().BeEmpty("an invitation is not a request");
    }

    [Fact]
    public async Task A_member_is_told_of_a_bigger_role_and_not_of_a_smaller_one()
    {
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organization = await OrganizationAsync(owner, "Open");

        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members", new { }, JsonOptions));

        await ChangeRoleAsync(owner, organization, member, "Administrator");

        (await NoticesAsync(member, organization, NewRole)).Should().ContainSingle()
            .Which.Should().Be(new Notice(
                $"{organization.Name} has made you an administrator.",
                $"/community-life/org/{organization.Id}"));

        await ChangeRoleAsync(owner, organization, member, "Member");

        (await NoticesAsync(member, organization, NewRole)).Should().ContainSingle("being stood down is not told");
        (await NoticesAsync(owner, organization, NewRole)).Should().BeEmpty("founding one is not being given a role in it");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record Organization(Guid Id, string Name);

    /// <summary>What a member reads, and where it takes them.</summary>
    private sealed record Notice(string Body, string? Route);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static async Task<Organization> OrganizationAsync(
        Person owner, string membershipPolicy, bool publish = true)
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

        var organization = new Organization(created.GetProperty("organizationId").GetGuid(), name);

        if (publish)
        {
            await PublishAsync(owner, organization);
        }

        return organization;
    }

    private static async Task PublishAsync(Person owner, Organization organization) =>
        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/publish", new { }, JsonOptions));

    /// <summary>Asks to join, and answers the request that is now waiting.</summary>
    private static async Task<Guid> AskAsync(Person person, Organization organization)
    {
        var asked = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members", new { }, JsonOptions));

        asked.GetProperty("status").GetString().Should().Be("Requested");

        return asked.GetProperty("membershipId").GetGuid();
    }

    private static async Task TakeBackAsync(Person person, Organization organization) =>
        await DataAsync(await person.Client.DeleteAsync(
            $"{Root}/organizations/{organization.Id}/members/me/request"));

    /// <summary>Lets somebody who waits in with a private link that an administrator makes for them.</summary>
    private static async Task UseLinkAsync(Person person, Person administrator, Organization organization)
    {
        var link = await DataAsync(await administrator.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/invitation-links", new { }, JsonOptions));

        var opened = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/invitation-links/open", new { code = Text(link, "code") }, JsonOptions));

        Text(opened, "status").Should().Be("Active");
    }

    private static async Task<Guid> InviteAsync(
        Person administrator, Organization organization, Person invited, string role)
    {
        var membership = await DataAsync(await administrator.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members/invitations",
            new { memberUserId = invited.Id, role },
            JsonOptions));

        membership.GetProperty("status").GetString().Should().Be("Invited");

        return membership.GetProperty("membershipId").GetGuid();
    }

    private static async Task AnswerAsync(
        Person person, Organization organization, Guid membershipId, object decision) =>
        await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members/{membershipId}/decision", decision, JsonOptions));

    private static async Task ChangeRoleAsync(
        Person administrator, Organization organization, Person member, string role)
    {
        var list = await DataAsync(await administrator.Client.GetAsync(
            $"{Root}/organizations/{organization.Id}/members?limit=50"));

        var membershipId = list.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("memberUserId").GetGuid() == member.Id)
            .GetProperty("membershipId").GetGuid();

        await DataAsync(await administrator.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organization.Id}/members/{membershipId}/role", new { role }, JsonOptions));
    }

    /// <summary>The person's notices about this organization under one title, newest first.</summary>
    private async Task<IReadOnlyList<Notice>> NoticesAsync(Person person, Organization organization, string title) =>
    [
        .. (await InboxAsync(person, organization))
            .Where(item => Text(item, "title") == title)
            .Select(item => new Notice(Text(item, "body")!, Text(item, "targetRoute")))
    ];

    /// <summary>
    /// The titles of all they have been told about this organization. Where nobody is to be told, looking for
    /// one title would pass as soon as somebody changed its words.
    /// </summary>
    private async Task<IReadOnlyList<string?>> TitlesAsync(Person person, Organization organization) =>
        [.. (await InboxAsync(person, organization)).Select(item => Text(item, "title"))];

    private async Task<IReadOnlyList<JsonElement>> InboxAsync(Person person, Organization organization)
    {
        await Factory.DrainOutboxAsync();

        var inbox = await DataAsync(await person.Client.GetAsync("/api/v1/notifications?take=50"));

        return
        [
            .. inbox.GetProperty("items").EnumerateArray()
                .Where(item => Text(item, "entityType") == "organization"
                    && Text(item, "entityId") == organization.Id.ToString())
        ];
    }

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
