using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Infrastructure.Hosting;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Who may read an event's guest list, and what it tells each of them about the people on it.
/// <para>
/// <b>Until 22 Dec 2026 an open list gave everybody the organizer's rows</b>: what each person had
/// written to the organizer, how many they were bringing, and whether and when they came through the
/// door. Opening a list is meant to show who is going. Who has arrived says who has not, and the
/// numbers say who is coming alone.
/// </para>
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeAttendeeListTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/community-life";

    /// <summary>What the guest in these tests writes to the organizer.</summary>
    private const string Note = "I use a wheelchair, and one of us does not eat meat.";

    /// <summary>Everything an open list tells anybody else about somebody who is going.</summary>
    private static readonly string[] WhatAnybodyReads =
        ["rsvpId", "attendeeUserId", "displayName", "status", "respondedAt"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityLifeAttendeeListTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A closed list ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every list starts closed. Somebody who is going is refused like anybody else, and so are staff:
    /// they may open any event, and who attends one is still not theirs to look up.
    /// </summary>
    [Fact]
    public async Task A_closed_list_is_refused_to_guests_strangers_and_staff()
    {
        var organizer = await PersonAsync();
        var guest = await PersonAsync();
        var stranger = await PersonAsync();
        var moderator = await StaffAsync("Moderator");
        var eventId = await EventStartingSoonAsync(organizer);

        await RespondAsync(guest, eventId);

        foreach (var reader in new[] { guest, stranger, moderator })
        {
            await ShouldKeepPrivateAsync(reader, eventId);
        }

        (await PeopleAsync(organizer, eventId)).Should().Equal(guest.Id);
    }

    // ── An open list ────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <b>Other people are told who is coming, and nothing more.</b> The fields are checked as a whole
    /// set, so giving them anything else fails here first.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_reads_who_is_going_and_nothing_else()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var undecided = await PersonAsync();
        var stranger = await PersonAsync();

        await RespondAsync(undecided, eventId, status: "Interested");

        (await PeopleAsync(organizer, eventId)).Should().BeEquivalentTo([guest.Id, undecided.Id]);
        (await PeopleAsync(stranger, eventId)).Should().Equal(
            [guest.Id], "somebody who might come has not said they are going");

        // All of it is there to be kept back, or being without it proves nothing.
        FilledIn(await RowAsync(organizer, eventId, guest))
            .Should().Contain(["note", "partySize", "checkedInAt"]);

        FilledIn(await RowAsync(stranger, eventId, guest)).Should().BeEquivalentTo(WhatAnybodyReads);
    }

    /// <summary>
    /// The status says it, and so does the time: a check-in moves the stored response time to the
    /// moment of arrival, so <c>respondedAt</c> gave away what <c>checkedInAt</c> no longer did.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_is_not_told_who_has_arrived()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var stranger = await PersonAsync();

        var organizers = await RowAsync(organizer, eventId, guest);
        var strangers = await RowAsync(stranger, eventId, guest);

        strangers.GetProperty("respondedAt").GetDateTimeOffset().Should().BeBefore(
            organizers.GetProperty("checkedInAt").GetDateTimeOffset(),
            "it is when they answered, and they answered before they came");

        Text(organizers, "status").Should().Be("CheckedIn");
        Text(strangers, "status").Should().Be("Going");
    }

    /// <summary>
    /// A filter is a question too. Asked for the people who are checked in, a list that kept to it
    /// would name them, whatever each row went on to say.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_cannot_ask_who_has_arrived()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var late = await PersonAsync();
        var stranger = await PersonAsync();

        await RespondAsync(late, eventId);

        (await PeopleAsync(organizer, eventId, "CheckedIn")).Should().Equal(guest.Id);
        (await PeopleAsync(organizer, eventId, "Going")).Should().Equal(late.Id);

        foreach (var asked in new[] { "CheckedIn", "Going", "NoShow" })
        {
            (await PeopleAsync(stranger, eventId, asked)).Should().BeEquivalentTo(
                [guest.Id, late.Id], $"asking for {asked} tells them no more than asking for nothing");
        }
    }

    /// <summary>
    /// Once an event is over, whoever did not come is recorded as absent. Dropping them from the list
    /// would name them to anybody who had read it the day before.
    /// </summary>
    [Fact]
    public async Task On_an_open_list_another_person_is_not_told_who_did_not_come()
    {
        var (eventId, organizer, guest) = await OpenListWithAnArrivalAsync();
        var absent = await PersonAsync();
        var stranger = await PersonAsync();

        await RespondAsync(absent, eventId);
        await MoveToAsync(eventId, TimeSpan.FromHours(-16));
        await SweepAsync();

        Text(await RowAsync(organizer, eventId, guest), "status").Should().Be("Attended");
        Text(await RowAsync(organizer, eventId, absent), "status").Should().Be("NoShow");

        (await PeopleAsync(stranger, eventId)).Should().BeEquivalentTo([guest.Id, absent.Id]);
        Text(await RowAsync(stranger, eventId, guest), "status").Should().Be("Going");
        Text(await RowAsync(stranger, eventId, absent), "status").Should().Be("Going");
    }

    // ── The door ────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A volunteer takes attendance and nothing else, so that is what they are shown: who has arrived,
    /// who is still expected, and how many to expect with them. The list stays closed to the other
    /// members, and what a guest wrote to the organizer is not on it.
    /// </summary>
    [Fact]
    public async Task While_the_door_is_open_a_volunteer_reads_who_has_arrived_and_no_note()
    {
        var (eventId, organizationId, owner, volunteer) = await DoorAsync();
        var member = await PersonAsync();
        var guest = await PersonAsync();
        var late = await PersonAsync();

        await JoinAsync(member, organizationId);
        await RespondAsync(guest, eventId, note: Note, partySize: 3);
        await RespondAsync(late, eventId);
        await CheckInAsync(volunteer, eventId, guest);

        await ShouldKeepPrivateAsync(member, eventId);

        var arrived = await RowAsync(volunteer, eventId, guest);

        FilledIn(await RowAsync(owner, eventId, guest)).Should().Contain("note");
        FilledIn(arrived).Should().BeEquivalentTo([.. WhatAnybodyReads, "partySize", "checkedInAt"]);
        Text(arrived, "status").Should().Be("CheckedIn");
        arrived.GetProperty("partySize").GetInt32().Should().Be(3);

        Text(await RowAsync(volunteer, eventId, late), "status").Should().Be("Going");
        (await PeopleAsync(volunteer, eventId, "CheckedIn")).Should().Equal(guest.Id);
    }

    /// <summary>
    /// They are shown it for the door, so it goes when the door does: closed until an hour before the
    /// event, and again twelve hours after it.
    /// </summary>
    [Fact]
    public async Task While_the_door_is_closed_a_volunteer_reads_the_list_like_anybody_else()
    {
        var (eventId, _, owner, volunteer) = await DoorAsync();
        var guest = await PersonAsync();

        await RespondAsync(guest, eventId, partySize: 3);
        await CheckInAsync(owner, eventId, guest);

        foreach (var startsIn in new[] { TimeSpan.FromDays(3), TimeSpan.FromHours(-16) })
        {
            await MoveToAsync(eventId, startsIn);
            await ShouldKeepPrivateAsync(volunteer, eventId);
        }

        await OpenListAsync(owner, eventId);

        var row = await RowAsync(volunteer, eventId, guest);

        FilledIn(row).Should().BeEquivalentTo(WhatAnybodyReads);
        Text(row, "status").Should().Be("Going");
    }

    /// <summary>
    /// The answer to a check-in is the guest's whole response, so it would hand a volunteer the note
    /// their list keeps back.
    /// </summary>
    [Fact]
    public async Task Checking_somebody_in_shows_their_note_to_an_organizer_and_not_to_a_volunteer()
    {
        var (eventId, _, owner, volunteer) = await DoorAsync();
        var first = await PersonAsync();
        var second = await PersonAsync();

        await RespondAsync(first, eventId, note: Note);
        await RespondAsync(second, eventId, note: Note);

        Text(await CheckInAsync(owner, eventId, first), "note").Should().Be(Note);
        Text(await CheckInAsync(volunteer, eventId, second), "note").Should().BeNull();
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

        await GiveRoleAsync(owner, organizationId, colleague, "Organizer");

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
    /// An event whose list its organizer has opened, and one guest who wrote to them and has arrived
    /// with company.
    /// </summary>
    private async Task<(Guid EventId, Person Organizer, Person Guest)> OpenListWithAnArrivalAsync()
    {
        var organizer = await PersonAsync();
        var guest = await PersonAsync();
        var eventId = await EventStartingSoonAsync(organizer);

        await RespondAsync(guest, eventId, note: Note, partySize: 3);
        await CheckInAsync(organizer, eventId, guest);
        await OpenListAsync(organizer, eventId);

        return (eventId, organizer, guest);
    }

    /// <summary>An organization's event whose door is open, and a volunteer to work it.</summary>
    private async Task<(Guid EventId, Guid OrganizationId, Person Owner, Person Volunteer)> DoorAsync()
    {
        var owner = await PersonAsync();
        var volunteer = await PersonAsync();
        var organizationId = await OrganizationAsync(owner);

        await GiveRoleAsync(owner, organizationId, volunteer, "Volunteer");

        return (await EventStartingSoonAsync(owner, organizationId), organizationId, owner, volunteer);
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
        Person person, Guid eventId, string status = "Going", string? note = null, int partySize = 1)
    {
        var responded = await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Root}/events/{eventId}/rsvp", new { status, partySize, note }, JsonOptions));

        Text(responded, "status").Should().Be(status);
    }

    /// <summary>Checks somebody in, and gives back what the platform answered whoever did it.</summary>
    private static async Task<JsonElement> CheckInAsync(Person recorder, Guid eventId, Person attendee)
    {
        var arrived = await DataAsync(await recorder.Client.PostAsJsonAsync(
            $"{Root}/events/{eventId}/check-ins",
            new { attendeeUserId = attendee.Id, method = "Manual" },
            JsonOptions));

        Text(arrived, "status").Should().Be("CheckedIn");

        return arrived;
    }

    /// <summary>
    /// Moves a three-hour event, to read it before or after its day. Through the event itself, because
    /// over HTTP a date in the past is refused.
    /// </summary>
    private async Task MoveToAsync(Guid eventId, TimeSpan startsIn)
    {
        var id = CommunityEventId.From(eventId);
        var now = DateTimeOffset.UtcNow;

        using var scope = Factory.Services.CreateScope();

        var database = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var communityEvent = await database.Set<CommunityEvent>().SingleAsync(stored => stored.Id == id);
        var schedule = communityEvent.Schedule.Reschedule(now + startsIn, now + startsIn + TimeSpan.FromHours(3));

        communityEvent.Reschedule(schedule.Value, baseRevision: null, changedBy: null, now)
            .IsSuccess.Should().BeTrue();

        await database.SaveChangesAsync();
    }

    /// <summary>One pass of the sweep that completes events and records who did not come.</summary>
    private Task SweepAsync() =>
        Factory.Services
            .GetServices<IHostedService>()
            .OfType<CommunityLifeLifecycleSweep>()
            .Single()
            .SweepAsync();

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

    private static async Task<Guid> JoinAsync(Person person, Guid organizationId)
    {
        var joined = await DataAsync(await person.Client.PostAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members", new { }, JsonOptions));

        return joined.GetProperty("membershipId").GetGuid();
    }

    /// <summary>Has somebody join, and then gives them this role.</summary>
    private static async Task GiveRoleAsync(Person owner, Guid organizationId, Person person, string role)
    {
        var membershipId = await JoinAsync(person, organizationId);

        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Root}/organizations/{organizationId}/members/{membershipId}/role",
            new { role },
            JsonOptions));
    }

    /// <summary>
    /// The rows of the guest list, as this reader is given them: all of theirs, or what they get when
    /// they ask for one status.
    /// </summary>
    private static async Task<IReadOnlyList<JsonElement>> ListAsync(
        Person reader, Guid eventId, string? status = null)
    {
        var query = status is null ? string.Empty : $"?status={status}";
        var list = await DataAsync(
            await reader.Client.GetAsync($"{Root}/events/{eventId}/attendees{query}"));

        return [.. list.GetProperty("items").EnumerateArray()];
    }

    private static async Task<IReadOnlyList<Guid>> PeopleAsync(
        Person reader, Guid eventId, string? status = null) =>
    [
        .. (await ListAsync(reader, eventId, status))
            .Select(row => row.GetProperty("attendeeUserId").GetGuid())
    ];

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

    /// <summary>The event is open to this reader, and its guest list is not.</summary>
    private static async Task ShouldKeepPrivateAsync(Person reader, Guid eventId)
    {
        // The event first, or being refused its list would say nothing about the list.
        await DataAsync(await reader.Client.GetAsync($"{Root}/events/{eventId}"));

        await ShouldRefuseAsync(
            await reader.Client.GetAsync($"{Root}/events/{eventId}/attendees"),
            HttpStatusCode.Forbidden,
            "community-life.event.attendee-list-private",
            "The organizer keeps this event's guest list private.");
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
