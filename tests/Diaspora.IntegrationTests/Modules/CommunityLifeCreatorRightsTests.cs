using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Analytics.Application.Projection;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Whoever created an organization runs it for as long as their membership says so, and no longer —
/// over HTTP.
/// <para>
/// <b>Until 22 Dec 2026 its creator ran it for ever.</b> Who created an organization is written once
/// and never changes, and four checks let that person in without looking at their membership. One who
/// had handed the organization on, been stood down, been removed or left could still edit it, read
/// who belongs to it and open it while it was private. Other modules went by who created it too:
/// its figures stayed theirs to read, and a report about it was a case against them. The download
/// of their own data gave them its page as it is now.
/// </para>
/// <para>
/// Every organization here keeps its member list to the people who run it. On one that shows the list
/// to its members, a creator who is now an ordinary member may rightly read it.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeCreatorRightsTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";
    private const string Analytics = "/api/v1/analytics";
    private const string Community = "/api/v1/community";
    private const string Privacy = "/api/v1/privacy";
    private const string Recommendations = "/api/v1/recommendations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifeCreatorRightsTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A creator who no longer runs it ─────────────────────────────────────────────────────

    [Fact]
    public async Task A_creator_who_hands_the_organization_on_and_leaves_has_no_say_in_it()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await ShouldRunItEvenWhilePrivateAsync(creator, organizationId);
        await HandOnAsync(creator, owner, organizationId);
        await LeaveAsync(creator, organizationId);

        await ShouldHaveNoSayAsync(creator, owner, organizationId);
    }

    [Fact]
    public async Task A_creator_who_is_stood_down_has_an_ordinary_members_say()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var member = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await ShouldRunItEvenWhilePrivateAsync(creator, organizationId);
        await JoinAsync(member, organizationId);
        await HandOnAsync(creator, owner, organizationId);

        using var _ = new AssertionScope();

        await ShouldNotRunItAsync(
            creator,
            organizationId,
            "community-life.organization.not-administrator",
            "Only an administrator of that organization can do that.");

        // Whether a private page opens to its members is not for this test to say, only that it
        // answers this one as it answers another.
        await SetVisibilityAsync(owner, organizationId, "Private");

        (await OpenAsync(creator, organizationId)).StatusCode.Should().Be(
            (await OpenAsync(member, organizationId)).StatusCode,
            "they are a member like any other");
    }

    [Fact]
    public async Task A_creator_who_is_removed_has_no_say_in_it()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await ShouldRunItEvenWhilePrivateAsync(creator, organizationId);

        var membershipId = await HandOnAsync(creator, owner, organizationId);

        await DataAsync(await owner.Client.DeleteAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}"));

        await ShouldHaveNoSayAsync(creator, owner, organizationId);
    }

    /// <summary>
    /// A page counts the visits of everybody but the people who run it, whoever they are now. The
    /// creator's were left out for good and a new owner's never were.
    /// </summary>
    [Fact]
    public async Task A_visit_is_counted_unless_the_visitor_runs_the_organization()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await ReadAsync(creator, organizationId);
        await HandOnAsync(creator, owner, organizationId);
        await LeaveAsync(creator, organizationId);
        await ReadAsync(owner, organizationId);

        (await ViewsAsync(owner, organizationId)).Should().Be(
            0, "each of them ran the organization when they opened it");

        await ReadAsync(creator, organizationId);

        (await ViewsAsync(owner, organizationId)).Should().Be(1, "it is anybody's visit now");
    }

    // ── What must go on working ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_owner_of_a_new_draft_can_edit_it_and_publish_it()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await DraftAsync(owner);

        await DataAsync(await EditAsync(owner, organizationId));

        Text(await ReadAsync(owner, organizationId), "status").Should().Be("Draft");

        await PublishAsync(owner, organizationId);

        Text(await ReadAsync(stranger, organizationId), "summary").Should().Be(
            "Edited by somebody who runs it.", "everybody can open it, as its owner left it");
    }

    /// <summary>
    /// <b>The one case the creator's way in is for</b>: an organization whose owner record was never
    /// written, which nobody could otherwise edit, publish or take down.
    /// </summary>
    [Fact]
    public async Task A_creator_with_no_record_in_the_organization_can_still_run_it()
    {
        var creator = await PersonAsync();
        var stranger = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await LoseTheRecordAsync(creator, organizationId);

        await ShouldRunItEvenWhilePrivateAsync(creator, organizationId);

        // Having no record lets in the creator and nobody else.
        await ShouldRefuseAsync(
            await EditAsync(stranger, organizationId),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-member",
            "You are not a member of that organization.");
    }

    [Fact]
    public async Task Staff_still_read_what_the_people_who_run_it_read_and_change_nothing()
    {
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await SetVisibilityAsync(owner, organizationId, "Private");

        var (staffId, _) = await SignInAsRoleAsync("Moderator");
        var staff = new Person(staffId, HttpClient);

        await ShouldSeeWhatItsAdministratorsSeeAsync(staff, organizationId);

        await ShouldRefuseAsync(
            await EditAsync(staff, organizationId),
            HttpStatusCode.Forbidden,
            "community-life.organization.not-member",
            "You are not a member of that organization.");
    }

    [Fact]
    public async Task An_event_stays_its_organizers_after_they_leave_the_organization()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);
        var eventId = await EventAsync(creator, organizationId);

        await HandOnAsync(creator, owner, organizationId);
        await LeaveAsync(creator, organizationId);

        (await EditAsync(creator, organizationId)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden, "the organization is no longer theirs");

        var edited = await DataAsync(await creator.Client.PatchAsJsonAsync(
            $"{Root}/events/{eventId}", new { title = "Still run by its organizer" }, JsonOptions));

        Text(edited, "title").Should().Be("Still run by its organizer");
    }

    // ── Its figures ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Analytics keeps its own note of whose an organization is, and that note named the creator.
    /// </summary>
    [Fact]
    public async Task An_organizations_figures_go_to_whoever_it_is_handed_to()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await Factory.DrainOutboxAsync();
        await ShouldBeAbleToReadTheFiguresAsync(creator, organizationId);
        await ShouldFindNoFiguresAsync(owner, organizationId);

        // An administrator still helps to run it, but it is no longer theirs.
        await HandOnAsync(creator, owner, organizationId, "Administrator");

        await Factory.DrainOutboxAsync();
        await ShouldBeAbleToReadTheFiguresAsync(owner, organizationId);
        await ShouldFindNoFiguresAsync(creator, organizationId);

        // Publishing it again is the next time analytics is told whose it is.
        await LeaveAsync(creator, organizationId);
        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/archive", new { }, JsonOptions));
        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/restore", new { }, JsonOptions));
        await PublishAsync(owner, organizationId);

        await Factory.DrainOutboxAsync();
        await ShouldBeAbleToReadTheFiguresAsync(owner, organizationId);
        await ShouldFindNoFiguresAsync(creator, organizationId);
    }

    [Fact]
    public async Task An_organization_handed_on_as_a_draft_is_its_new_owners_from_the_first_figure()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await DraftAsync(creator);

        // Nobody joins a draft or is invited to one. Until 22 Dec 2026 a draft could invite its next
        // owner, and those who accepted are still in it.
        await AlreadyOwnsItAsync(owner, organizationId);

        await GiveRoleAsync(
            owner, organizationId, await MembershipIdAsync(creator, organizationId), "Member");

        await Factory.DrainOutboxAsync();
        await ShouldFindNoFiguresAsync(owner, organizationId);

        await PublishAsync(owner, organizationId);

        await Factory.DrainOutboxAsync();
        await ShouldBeAbleToReadTheFiguresAsync(owner, organizationId);
        await ShouldFindNoFiguresAsync(creator, organizationId);
    }

    /// <summary>
    /// Recommendations keeps a note too, and suggests promoting an organization to whoever it names.
    /// </summary>
    [Fact]
    public async Task Promoting_an_organization_is_suggested_to_whoever_it_is_handed_to()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await Factory.DrainOutboxAsync();
        (await SuggestedToPromoteAsync(creator)).Should().Equal(organizationId);
        (await SuggestedToPromoteAsync(owner)).Should().BeEmpty();

        await HandOnAsync(creator, owner, organizationId);

        await Factory.DrainOutboxAsync();
        (await SuggestedToPromoteAsync(owner)).Should().Equal(organizationId);
        (await SuggestedToPromoteAsync(creator)).Should().BeEmpty();
    }

    /// <summary>
    /// A person's overview counts what was saved while it was theirs. A save of an organization was
    /// counted for its creator, however long ago they had handed it on.
    /// </summary>
    [Fact]
    public async Task A_save_of_an_organization_is_counted_for_whoever_owns_it()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var reader = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await HandOnAsync(creator, owner, organizationId);

        await DataAsync(await reader.Client.PostAsJsonAsync(
            $"{Community}/bookmarks",
            new { contentType = "organization", contentId = organizationId },
            JsonOptions));

        await Factory.DrainOutboxAsync();
        await AddUpTheFiguresAsync();

        (await SavesInOverviewAsync(owner)).Should().Be(1);
        (await SavesInOverviewAsync(creator)).Should().Be(0);
    }

    // ── Who answers for it ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Only the person a case names may see it, ask for a review of it or appeal.</b> One opened
    /// by a report through Community named the creator, who might have left, and so the owner could
    /// do none of that, and could report their own page.
    /// </summary>
    [Fact]
    public async Task A_report_through_community_is_about_whoever_owns_the_organization()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        await HandOnAsync(creator, owner, organizationId);
        await LeaveAsync(creator, organizationId);

        await ShouldRefuseAsync(
            await ReportAsync(owner, organizationId),
            HttpStatusCode.BadRequest,
            "community.report.self-content",
            "You cannot report your own content.");

        await DataAsync(await ReportAsync(creator, organizationId));
        await Factory.DrainOutboxAsync();

        await SignInAsRoleAsync("Moderator");

        var opened = await DataAsync(await HttpClient.GetAsync(
            $"/api/v1/trust/moderation/cases?contentType=organization&contentId={organizationId}"));

        Id(opened, "authorId").Should().Be(owner.Id, "they answer for it now");
    }

    // ── The download of their own data ──────────────────────────────────────────────────────

    /// <summary>
    /// That they created it stays theirs to take away. What its page says does not, once other people
    /// run it: they wrote it, their contact details are on it, and it may be private.
    /// </summary>
    [Fact]
    public async Task A_creator_who_no_longer_runs_it_takes_away_only_that_they_created_it()
    {
        var creator = await PersonAsync();
        var owner = await PersonAsync();
        var organizationId = await OrganizationAsync(creator);

        Text(await InTheirDownloadAsync(creator, organizationId), "mission").Should().Be(
            "To look after each other.", "it is theirs while they run it");

        await HandOnAsync(creator, owner, organizationId);
        await ShouldTakeAwayOnlyThatTheyCreatedItAsync(creator, organizationId);

        await LeaveAsync(creator, organizationId);
        await ShouldTakeAwayOnlyThatTheyCreatedItAsync(creator, organizationId);
    }

    // ── What running it means ───────────────────────────────────────────────────────────────

    private static async Task ShouldRunItEvenWhilePrivateAsync(Person person, Guid organizationId)
    {
        await SetVisibilityAsync(person, organizationId, "Private");
        await DataAsync(await EditAsync(person, organizationId));
        await ShouldSeeWhatItsAdministratorsSeeAsync(person, organizationId);
        await SetVisibilityAsync(person, organizationId, "Public");
    }

    private static async Task ShouldSeeWhatItsAdministratorsSeeAsync(
        Person person, Guid organizationId)
    {
        PendingRequestCount(await ReadAsync(person, organizationId)).Should().Be(0);

        await DataAsync(await MembersAsync(person, organizationId));
        await DataAsync(await DashboardAsync(person, organizationId));
    }

    /// <summary>
    /// Everything that let the creator in, for one who has gone: what only the people who run it may
    /// do, and the page itself once it is private. Each is asked whatever the others answered, so a
    /// failure names every one that is still open.
    /// </summary>
    private static async Task ShouldHaveNoSayAsync(
        Person creator, Person owner, Guid organizationId)
    {
        using var _ = new AssertionScope();

        await ShouldNotRunItAsync(
            creator,
            organizationId,
            "community-life.organization.not-member",
            "You are not a member of that organization.");

        await SetVisibilityAsync(owner, organizationId, "Private");

        await ShouldRefuseAsync(
            await OpenAsync(creator, organizationId),
            HttpStatusCode.NotFound,
            "community-life.organization.not-found",
            "That organization does not exist, or you cannot see it.");
    }

    /// <summary>
    /// A write, the dashboard behind the same check, the member list, and what the page tells the
    /// people who run it.
    /// </summary>
    private static async Task ShouldNotRunItAsync(
        Person person, Guid organizationId, string code, string detail)
    {
        await ShouldRefuseAsync(
            await EditAsync(person, organizationId), HttpStatusCode.Forbidden, code, detail);

        await ShouldRefuseAsync(
            await DashboardAsync(person, organizationId), HttpStatusCode.Forbidden, code, detail);

        (await MembersAsync(person, organizationId)).StatusCode.Should().Be(
            HttpStatusCode.Forbidden, "only the people who run it may see who belongs");

        PendingRequestCount(await ReadAsync(person, organizationId)).Should().BeNull(
            "who is waiting to join is for the people who run it");
    }

    private static async Task ShouldBeAbleToReadTheFiguresAsync(Person person, Guid organizationId) =>
        await DataAsync(await FiguresAsync(person, organizationId));

    private static async Task ShouldFindNoFiguresAsync(Person person, Guid organizationId) =>
        (await FiguresAsync(person, organizationId)).StatusCode.Should().Be(
            HttpStatusCode.NotFound, "they are not this person's to read");

    private static async Task ShouldTakeAwayOnlyThatTheyCreatedItAsync(
        Person creator, Guid organizationId) =>
        (await InTheirDownloadAsync(creator, organizationId)).EnumerateObject()
            .Select(property => property.Name)
            .Should().BeEquivalentTo("organisationId", "name", "createdAt");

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

    /// <summary>An unpublished organization, which only its owner can open.</summary>
    private static async Task<Guid> DraftAsync(Person owner)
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
                membershipPolicy = "Open",
                isMembershipPublic = false
            },
            JsonOptions));

        return Id(created, "organizationId");
    }

    /// <summary>A published organization anybody may join, owned by the caller.</summary>
    private static async Task<Guid> OrganizationAsync(Person owner)
    {
        var organizationId = await DraftAsync(owner);

        await PublishAsync(owner, organizationId);

        return organizationId;
    }

    private static async Task PublishAsync(Person owner, Guid organizationId) =>
        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/publish", new { }, JsonOptions));

    /// <summary>Answers with the membership.</summary>
    private static async Task<Guid> JoinAsync(Person person, Guid organizationId) =>
        Id(
            await DataAsync(await person.Client.PostAsJsonAsync(
                $"{Root}/organizations/{organizationId}/members", new { }, JsonOptions)),
            "membershipId");

    /// <summary>
    /// The next owner joins, is asked to take it over and accepts, and then stands the creator down
    /// further, or leaves them the administrator they have become. Answers with the creator's
    /// membership.
    /// </summary>
    private static async Task<Guid> HandOnAsync(
        Person creator, Person owner, Guid organizationId, string creatorBecomes = "Member")
    {
        var offers = $"{Root}/organizations/{organizationId}/ownership-offers";
        var offer = await DataAsync(await creator.Client.PostAsJsonAsync(
            offers, new { membershipId = await JoinAsync(owner, organizationId) }, JsonOptions));

        await DataAsync(await owner.Client.PostAsync($"{offers}/{Id(offer, "offerId")}/accept", null));

        var membershipId = await MembershipIdAsync(creator, organizationId);

        await GiveRoleAsync(owner, organizationId, membershipId, creatorBecomes);

        return membershipId;
    }

    private static async Task GiveRoleAsync(
        Person administrator, Guid organizationId, Guid membershipId, string role)
    {
        var changed = await DataAsync(await administrator.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role",
            new { role },
            JsonOptions));

        Text(changed, "role").Should().Be(role);
    }

    private static async Task<Guid> MembershipIdAsync(Person person, Guid organizationId)
    {
        var mine = await DataAsync(await person.Client.GetAsync($"{Root}/memberships/mine"));

        return Id(
            mine.GetProperty("items").EnumerateArray()
                .Single(item => Id(item, "organizationId") == organizationId),
            "membershipId");
    }

    private static async Task LeaveAsync(Person person, Guid organizationId) =>
        await DataAsync(await person.Client.DeleteAsync(
            $"{Root}/organizations/{organizationId}/members/me"));

    private static async Task SetVisibilityAsync(
        Person person, Guid organizationId, string visibility)
    {
        var changed = await DataAsync(await person.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}", new { visibility }, JsonOptions));

        Text(changed, "visibility").Should().Be(visibility);
    }

    private static Task<HttpResponseMessage> EditAsync(Person person, Guid organizationId) =>
        person.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organizationId}",
            new { summary = "Edited by somebody who runs it." },
            JsonOptions);

    private static Task<HttpResponseMessage> MembersAsync(Person person, Guid organizationId) =>
        person.Client.GetAsync($"{Root}/organizations/{organizationId}/members");

    private static Task<HttpResponseMessage> DashboardAsync(Person person, Guid organizationId) =>
        person.Client.GetAsync($"{Root}/organizations/{organizationId}/dashboard");

    private static Task<HttpResponseMessage> FiguresAsync(Person person, Guid organizationId) =>
        person.Client.GetAsync($"{Analytics}/content/organization/{organizationId}");

    /// <summary>The organizations the person is told they could pay to promote.</summary>
    private static async Task<List<Guid>> SuggestedToPromoteAsync(Person person)
    {
        var suggestions = await DataAsync(
            await person.Client.GetAsync($"{Recommendations}/monetization"));

        return
        [
            .. suggestions.EnumerateArray()
                .Where(suggestion => Text(suggestion, "subjectType") == "Organization")
                .Select(suggestion => Id(suggestion, "subjectId"))
        ];
    }

    /// <summary>Folds everything recorded so far into the figures people read.</summary>
    private async Task AddUpTheFiguresAsync()
    {
        int added;

        do
        {
            using var scope = Factory.Services.CreateScope();

            added = await scope.ServiceProvider
                .GetRequiredService<AnalyticsProjectionService>()
                .RunOnceAsync();
        }
        while (added > 0);
    }

    private static async Task<double> SavesInOverviewAsync(Person person)
    {
        var overview = await DataAsync(await person.Client.GetAsync($"{Analytics}/creators/me"));

        return overview.GetProperty("metrics").EnumerateArray()
            .Single(metric => Text(metric, "key") == "content.saves")
            .GetProperty("value").GetProperty("value").GetDouble();
    }

    private static Task<HttpResponseMessage> ReportAsync(Person person, Guid organizationId) =>
        person.Client.PostAsJsonAsync(
            $"{Community}/reports",
            new { contentType = "organization", contentId = organizationId, reason = "spam" },
            JsonOptions);

    /// <summary>What the download of the person's own data says of one they created.</summary>
    private static async Task<JsonElement> InTheirDownloadAsync(Person person, Guid organizationId)
    {
        var download = await DataAsync(await person.Client.GetAsync($"{Privacy}/export"));

        return download.GetProperty("sections").EnumerateArray()
            .Single(section => Text(section, "dataSet") == "organisations you created")
            .GetProperty("records").EnumerateArray()
            .Single(record => Id(record, "organisationId") == organizationId);
    }

    private static Task<HttpResponseMessage> OpenAsync(Person person, Guid organizationId) =>
        person.Client.GetAsync($"{Root}/organizations/{organizationId}");

    private static async Task<JsonElement> ReadAsync(Person person, Guid organizationId) =>
        await DataAsync(await OpenAsync(person, organizationId));

    private static async Task<int> ViewsAsync(Person owner, Guid organizationId) =>
        (await DataAsync(await DashboardAsync(owner, organizationId)))
            .GetProperty("analytics").GetProperty("viewCount").GetInt32();

    private static async Task<Guid> EventAsync(Person organizer, Guid organizationId)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(14);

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
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" }
            },
            JsonOptions));

        return Id(created, "eventId");
    }

    /// <summary>Puts a second owner in the database, from before there was a rule against it.</summary>
    private async Task AlreadyOwnsItAsync(Person person, Guid organizationId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        context.Add(OrganizationMembership.Open(
            OrganizationMembershipId.From(Guid.NewGuid()),
            OrganizationId.From(organizationId),
            UserId.From(person.Id),
            MembershipStatus.Active,
            MembershipRole.Owner,
            Guid.NewGuid(),
            DateTimeOffset.UtcNow).Value);

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Takes the person's membership out of the database. No route does this: creating an
    /// organization saves it and its owner together, and nothing deletes a membership.
    /// </summary>
    private async Task LoseTheRecordAsync(Person person, Guid organizationId)
    {
        var organization = OrganizationId.From(organizationId);
        var member = UserId.From(person.Id);

        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        context.Remove(await context.Set<OrganizationMembership>().SingleAsync(membership =>
            membership.OrganizationId == organization && membership.MemberUserId == member));

        await context.SaveChangesAsync();
    }

    private static async Task ShouldRefuseAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string detail)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);
        Text(problem.RootElement, "detail").Should().Be(detail);
    }

    /// <summary>How many people are waiting to join, or null when the caller is not told.</summary>
    private static int? PendingRequestCount(JsonElement organization) =>
        organization.GetProperty("statistics").TryGetProperty("pendingRequestCount", out var count)
            && count.ValueKind == JsonValueKind.Number
                ? count.GetInt32()
                : null;

    private static Guid Id(JsonElement element, string name) => element.GetProperty(name).GetGuid();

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
