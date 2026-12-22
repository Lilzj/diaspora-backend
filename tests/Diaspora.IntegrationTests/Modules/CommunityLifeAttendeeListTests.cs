using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Who may read an event's guest list, and what it tells each of them about the people on it.
/// <para>
/// <b>Until 22 Dec 2026 an open list gave everybody the organizer's rows</b>: what each person had
/// written to the organizer, and when they came through the door. Opening a list is meant to show who
/// is going.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeAttendeeListTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    /// <summary>What the guest in these tests writes to the organizer.</summary>
    private const string Note = "I use a wheelchair, and I am coming on my own.";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifeAttendeeListTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A closed list ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every list starts closed. Somebody who is going is refused like anybody else, and so are staff:
    /// they may open any event, and who attends one is still not theirs to look up.
    /// </summary>
    [Fact]
    public async Task A_closed_list_is_refused_to_everybody_but_the_organizer()
    {
        var organizer = await PersonAsync();
        var guest = await PersonAsync();
        var stranger = await PersonAsync();
        var moderator = await StaffAsync("Moderator");
        var eventId = await EventStartingSoonAsync(organizer);

        await RespondAsync(guest, eventId);

        foreach (var reader in new[] { guest, stranger, moderator })
        {
            // The event is open to them, or being refused its list would say nothing about the list.
            await DataAsync(await reader.Client.GetAsync($"{Root}/events/{eventId}"));

            await ShouldRefuseAsync(
                await reader.Client.GetAsync($"{Root}/events/{eventId}/attendees"),
                HttpStatusCode.Forbidden,
                "community-life.event.attendee-list-private",
                "The organizer keeps this event's guest list private.");
        }

        (await PeopleAsync(organizer, eventId)).Should().Equal(guest.Id);
    }

    // ── An open list ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>What somebody tells the organizer is for the organizer.</b> The fields are checked as a whole
    /// set, so giving other people anything more fails here first.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_reads_who_is_going_and_no_note()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var undecided = await PersonAsync();
        var stranger = await PersonAsync();

        await RespondAsync(undecided, eventId, status: "Interested");

        (await PeopleAsync(organizer, eventId)).Should().BeEquivalentTo([guest.Id, undecided.Id]);
        (await PeopleAsync(stranger, eventId)).Should().Equal(
            [guest.Id], "somebody who might come has not said they are going");

        // Both are there to be kept back, or being without them proves nothing.
        FilledIn(await RowAsync(organizer, eventId, guest)).Should().Contain(["note", "checkedInAt"]);

        FilledIn(await RowAsync(stranger, eventId, guest)).Should().BeEquivalentTo(
            ["rsvpId", "attendeeUserId", "displayName", "status", "partySize", "respondedAt"]);
    }

    /// <summary>
    /// A check-in moves the stored response time to the moment of arrival, so leaving
    /// <c>checkedInAt</c> off the row is not enough: <c>respondedAt</c> said the same.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_is_not_told_when_somebody_arrived()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var stranger = await PersonAsync();

        var arrivedAt = (await RowAsync(organizer, eventId, guest))
            .GetProperty("checkedInAt").GetDateTimeOffset();

        (await RowAsync(stranger, eventId, guest)).GetProperty("respondedAt").GetDateTimeOffset()
            .Should().BeBefore(arrivedAt, "it is when they answered, and they answered before they came");
    }

    // ── The organizers ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The notes reach everybody who runs the event, whether its list is open or closed: whoever set
    /// it up, and whoever the organization behind it has made an organizer.
    /// </summary>
    [Fact]
    public async Task Everybody_who_organizes_the_event_still_reads_the_notes()
    {
        var owner = await PersonAsync();
        var colleague = await PersonAsync();
        var guest = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await MakeOrganizerAsync(owner, organizationId, colleague);

        var eventId = await EventStartingSoonAsync(owner, organizationId);

        await RespondAsync(guest, eventId, note: Note);

        Text(await RowAsync(owner, eventId, guest), "note").Should().Be(Note);
        Text(await RowAsync(colleague, eventId, guest), "note").Should().Be(Note);

        await OpenListAsync(owner, eventId);

        Text(await RowAsync(owner, eventId, guest), "note").Should().Be(Note);
        Text(await RowAsync(colleague, eventId, guest), "note").Should().Be(Note);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return SignedIn(auth.User.Id, auth.Tokens.AccessToken);
    }

    private async Task<Person> StaffAsync(string role)
    {
        var (userId, auth) = await SignInAsRoleAsync(role);

        return SignedIn(userId, auth.Tokens.AccessToken);
    }

    /// <summary>A client of their own, so that signing the next person in does not sign them out.</summary>
    private Person SignedIn(Guid userId, string accessToken)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return new Person(userId, client);
    }

    /// <summary>
    /// An event whose list its organizer has opened, and one guest who wrote to them and has arrived.
    /// </summary>
    private async Task<(Guid EventId, Person Organizer, Person Guest)> OpenListWithAnArrivalAsync()
    {
        var organizer = await PersonAsync();
        var guest = await PersonAsync();
        var eventId = await EventStartingSoonAsync(organizer);

        await RespondAsync(guest, eventId, note: Note);
        await CheckInAsync(organizer, eventId, guest);
        await OpenListAsync(organizer, eventId);

        return (eventId, organizer, guest);
    }

    /// <summary>An event whose door is already open: it opens an hour before the start.</summary>
    private static async Task<Guid> EventStartingSoonAsync(Person organizer, Guid? organizationId = null)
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

    private static async Task OpenListAsync(Person organizer, Guid eventId)
    {
        var updated = await DataAsync(await organizer.Client.PatchAsJsonAsync(
            $"{Root}/events/{eventId}", new { isAttendeeListPublic = true }, JsonOptions));

        updated.GetProperty("isAttendeeListPublic").GetBoolean().Should().BeTrue();
    }

    private static async Task RespondAsync(
        Person person, Guid eventId, string status = "Going", string? note = null)
    {
        var responded = await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Root}/events/{eventId}/rsvp", new { status, partySize = 1, note }, JsonOptions));

        Text(responded, "status").Should().Be(status);
    }

    private static async Task CheckInAsync(Person organizer, Guid eventId, Person attendee)
    {
        var arrived = await DataAsync(await organizer.Client.PostAsJsonAsync(
            $"{Root}/events/{eventId}/check-ins",
            new { attendeeUserId = attendee.Id, method = "Manual" },
            JsonOptions));

        Text(arrived, "status").Should().Be("CheckedIn");
    }

    /// <summary>A published organization owned by the caller, which anybody may join.</summary>
    private static async Task<Guid> OrganizationAsync(Person owner)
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
                membershipPolicy = "Open"
            },
            JsonOptions));

        var organizationId = created.GetProperty("organizationId").GetGuid();

        await DataAsync(await owner.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/publish", new { }, JsonOptions));

        return organizationId;
    }

    private static async Task MakeOrganizerAsync(Person owner, Guid organizationId, Person person)
    {
        var joined = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members", new { }, JsonOptions));

        var membershipId = joined.GetProperty("membershipId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role",
            new { role = "Organizer" },
            JsonOptions));
    }

    /// <summary>The rows of the guest list, as this reader is given them.</summary>
    private static async Task<IReadOnlyList<JsonElement>> ListAsync(Person reader, Guid eventId)
    {
        var list = await DataAsync(await reader.Client.GetAsync($"{Root}/events/{eventId}/attendees"));

        return [.. list.GetProperty("items").EnumerateArray()];
    }

    private static async Task<IReadOnlyList<Guid>> PeopleAsync(Person reader, Guid eventId) =>
        [.. (await ListAsync(reader, eventId)).Select(row => row.GetProperty("attendeeUserId").GetGuid())];

    /// <summary>What the list tells this reader about one person.</summary>
    private static async Task<JsonElement> RowAsync(Person reader, Guid eventId, Person about) =>
        (await ListAsync(reader, eventId)).Single(
            row => row.GetProperty("attendeeUserId").GetGuid() == about.Id);

    /// <summary>The fields of a response that hold something, whether the rest are null or left out.</summary>
    private static IReadOnlyList<string> FilledIn(JsonElement element) =>
    [
        .. element.EnumerateObject()
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .Select(field => field.Name)
    ];

    private static async Task ShouldRefuseAsync(
        HttpResponseMessage response, HttpStatusCode status, string code, string detail)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(status, body);

        using var problem = JsonDocument.Parse(body);

        Text(problem.RootElement, "code").Should().Be(code);
        Text(problem.RootElement, "detail").Should().Be(detail);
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
