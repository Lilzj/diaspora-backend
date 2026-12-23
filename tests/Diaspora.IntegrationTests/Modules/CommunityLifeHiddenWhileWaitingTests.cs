using System.Globalization;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Somebody who asks for their account to be deleted is told it is hidden straight away. The events only they
/// run, an organization only they belong to and their line on other people's lists go with the account thirty
/// days later, so nobody finds them from the moment they ask (23 Dec 2026).
/// </summary>
[Collection(CommunityCollection.Name)]
public sealed class CommunityLifeHiddenWhileWaitingTests : HiddenWhileWaitingTestBase
{
    private const string Root = "/api/v1/community-life";

    private static readonly TestStreet Street = new(-4.6211, 55.4561);

    public CommunityLifeHiddenWhileWaitingTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task An_event_only_they_run_is_nowhere_while_they_wait_and_back_when_they_sign_in()
    {
        var organizer = await MemberAsync();
        var reader = await MemberAsync();
        var guest = Factory.CreateClient();

        var around = await AroundAsync(guest, "upcomingEventCount");
        var inTheCountry = await InCountryAsync(reader.Client, Country, "events");

        var words = Words("picnic");
        var gathering = await EventAsync(organizer, words, Street);
        var address = await SlugAsync(guest, $"{Root}/events/{gathering}");

        await HiddenWhileWaitingAsync(organizer, new Dictionary<string, Func<Task<int>>>
        {
            ["the search"] = Lists(guest, $"{Root}/events?q={words}", gathering),
            ["the search around a point"] = Lists(guest, $"{Root}/events?{Street.Near}", gathering),
            ["the search as a member"] = Lists(reader.Client, $"{Root}/events?q={words}", gathering),
            ["the calendar"] = Lists(guest, $"{Root}/calendar?countryCode={Country}&{ThisWeek()}", gathering),
            ["the map"] = Lists(
                reader.Client, $"/api/v1/location/nearby?{Street.Near}&resourceTypes=events", gathering),
            ["the number around a point"] = Above(around, () => AroundAsync(guest, "upcomingEventCount")),
            ["the number in the country"] = Above(
                inTheCountry, () => InCountryAsync(reader.Client, Country, "events")),
            ["the event"] = Opens(guest, $"{Root}/events/{gathering}"),
            ["the event by its address"] = Opens(guest, $"{Root}/events/{address}")
        });
    }

    [Fact]
    public async Task A_series_only_they_run_is_nowhere_with_every_one_of_its_dates()
    {
        var organizer = await MemberAsync();
        var guest = Factory.CreateClient();

        var words = Words("chorus");
        var series = await SeriesAsync(organizer, words);
        var address = await SlugAsync(guest, $"{Root}/events/series/{series}");
        var date = (await GetAsync(guest, $"{Root}/events/series/{series}/occurrences"))
            .GetProperty("items")[0].GetProperty("occurrenceId").GetGuid();

        await HiddenWhileWaitingAsync(organizer, new Dictionary<string, Func<Task<int>>>
        {
            ["the list of series"] = Lists(guest, $"{Root}/events/series?q={words}", series),
            ["the search for events"] = Lists(guest, $"{Root}/events?q={words}", date),
            ["the series"] = Opens(guest, $"{Root}/events/series/{series}"),
            ["the series by its address"] = Opens(guest, $"{Root}/events/series/{address}"),
            ["its dates"] = Opens(guest, $"{Root}/events/series/{series}/occurrences"),
            ["one date"] = Opens(guest, $"{Root}/events/occurrences/{date}"),
            ["one date as an event"] = Opens(guest, $"{Root}/events/{date}")
        });
    }

    /// <summary>It closes with the account, and what it runs goes with it.</summary>
    [Fact]
    public async Task An_organization_nobody_else_belongs_to_is_nowhere_with_what_it_runs()
    {
        var founder = await MemberAsync();
        var guest = Factory.CreateClient();

        var around = await AroundAsync(guest, "organizationCount");

        var words = Words("lodge");
        var lodge = await OrganizationAsync(founder, words, Street);
        var gathering = await EventAsync(founder, $"{words} evening", Street, lodge);
        var address = await SlugAsync(guest, $"{Root}/organizations/{lodge}");

        await HiddenWhileWaitingAsync(founder, new Dictionary<string, Func<Task<int>>>
        {
            ["the directory"] = Lists(guest, $"{Root}/organizations?q={words}", lodge),
            ["the directory around a point"] = Lists(guest, $"{Root}/organizations?{Street.Near}", lodge),
            ["the number around a point"] = Above(around, () => AroundAsync(guest, "organizationCount")),
            ["the organization"] = Opens(guest, $"{Root}/organizations/{lodge}"),
            ["the organization by its address"] = Opens(guest, $"{Root}/organizations/{address}"),
            ["its event in the search"] = Lists(guest, $"{Root}/events?organizationId={lodge}", gathering),
            ["its event"] = Opens(guest, $"{Root}/events/{gathering}")
        });
    }

    /// <summary>
    /// An organization that others belong to does not close, so neither does what one of them set up for it.
    /// </summary>
    [Fact]
    public async Task What_they_set_up_for_an_organization_of_others_stays()
    {
        var owner = await MemberAsync();
        var administrator = await MemberAsync();
        var guest = Factory.CreateClient();

        var words = Words("fair");
        var organization = await OrganizationAsync(owner, words, Street);
        await JoinOrganizationAsync(administrator, organization, owner, "Administrator");
        var gathering = await EventAsync(administrator, $"{words} day", Street, organization);
        var update = await UpdateAsync(
            administrator, $"The {words} opens at nine.", Street, publishAsOrganizationId: organization);
        var reader = await MemberAsync();

        await AskToBeDeletedAsync(administrator);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the organization"] = Opens(guest, $"{Root}/organizations/{organization}"),
            ["the directory"] = Lists(guest, $"{Root}/organizations?q={words}", organization),
            ["the event"] = Opens(guest, $"{Root}/events/{gathering}"),
            ["the search"] = Lists(guest, $"{Root}/events?q={words}", gathering),
            ["what it told people"] = Opens(reader.Client, $"/api/v1/community/posts/{update}"),
            ["everything it told people"] = Lists(
                reader.Client, $"/api/v1/community/feeds/organization?subjectId={organization}", update)
        }, 1)).Should().BeEmpty("others run it too");
    }

    /// <summary>
    /// Whoever joined would bring it back for everybody, and the account could not be deleted while they belong.
    /// So each way in is shut, and open again when the owner signs in.
    /// </summary>
    [Fact]
    public async Task Nobody_joins_an_organization_that_closes_with_the_account_of_its_owner()
    {
        var founder = await MemberAsync();
        var stranger = await MemberAsync();
        var invited = await MemberAsync();
        var holder = await MemberAsync();

        var organization = await OrganizationAsync(founder, Words("brass band"), Street);
        var members = $"{Root}/organizations/{organization}/members";
        var decision = $"{members}/" + (await PostAsync(
            founder, $"{members}/invitations", new { memberUserId = invited.Id })).GetProperty("membershipId") + "/decision";
        var link = new
        {
            code = (await PostAsync(founder, $"{Root}/organizations/{organization}/invitation-links"))
                .GetProperty("code").GetString()
        };

        await AskToBeDeletedAsync(founder);

        await RefusesAsForNothingAsync(
            stranger.Client, HttpMethod.Post, Root + "/organizations/{0}/members", organization, new { });
        (await RefusalAsync(invited, decision, new { approve = true }))
            .Should().Be("community-life.organization.not-found", "its page says so too");
        (await RefusalAsync(holder, $"{Root}/invitation-links/open", link))
            .Should().Be("community-life.invitation.cancelled");
        (await Opens(stranger.Client, $"{Root}/organizations/{organization}")()).Should().Be(0);

        await SignInAgainAsync(founder);

        await PostAsync(stranger, members);
        await PostAsync(invited, decision, new { approve = true });
        await PostAsync(holder, $"{Root}/invitation-links/open", link);
    }

    [Fact]
    public async Task An_invitation_to_an_organization_that_closes_can_be_declined()
    {
        var founder = await MemberAsync();
        var invited = await MemberAsync();

        var organization = await OrganizationAsync(founder, Words("quartet"), Street);
        var members = $"{Root}/organizations/{organization}/members";
        var invitation = (await PostAsync(founder, $"{members}/invitations", new { memberUserId = invited.Id }))
            .GetProperty("membershipId");

        await AskToBeDeletedAsync(founder);

        (await PostAsync(invited, $"{members}/{invitation}/decision", new { approve = false }))
            .GetProperty("status").GetString().Should().Be("Rejected");
    }

    /// <summary>
    /// Somebody may have joined at the very moment the owner asked. Then the deletion has to wait for them, and
    /// what does not close is not hidden.
    /// </summary>
    [Fact]
    public async Task An_organization_that_somebody_else_belongs_to_stays_while_its_owner_waits()
    {
        var owner = await MemberAsync();
        var member = await MemberAsync();
        var guest = Factory.CreateClient();

        var words = Words("regiment");
        var organization = await OrganizationAsync(owner, words, Street);
        await PostAsync(member, $"{Root}/organizations/{organization}/members");

        await Factory.DeletionDueAtAsync(owner.Id, DateTimeOffset.UtcNow.AddDays(20));

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the organization"] = Opens(guest, $"{Root}/organizations/{organization}"),
            ["the directory"] = Lists(guest, $"{Root}/organizations?q={words}", organization)
        }, 1)).Should().BeEmpty("somebody else belongs to it");
    }

    /// <summary>Whoever runs it still sees them: the place is held, and they may be back tomorrow.</summary>
    [Fact]
    public async Task Their_line_is_off_the_lists_that_others_read()
    {
        var owner = await MemberAsync();
        var leaving = await MemberAsync();
        var other = await MemberAsync();

        var organization = await OrganizationAsync(owner, Words("choir"), Street);
        var gathering = await EventAsync(owner, Words("rehearsal"), Street, organization);

        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/organizations/{organization}", new { isMembershipPublic = true }, JsonOptions));
        await DataAsync(await owner.Client.PatchAsJsonAsync(
            $"{Root}/events/{gathering}", new { isAttendeeListPublic = true }, JsonOptions));

        foreach (var person in (WaitingTestMember[])[leaving, other])
        {
            await PostAsync(person, $"{Root}/organizations/{organization}/members");
            await AnswerAsync(person, gathering);
        }

        var members = $"{Root}/organizations/{organization}/members";
        var attendees = $"{Root}/events/{gathering}/attendees";

        await HiddenWhileWaitingAsync(leaving, new Dictionary<string, Func<Task<int>>>
        {
            ["who belongs"] = Lists(other.Client, members, leaving.Id),
            ["who is coming"] = Lists(other.Client, attendees, leaving.Id)
        });

        await AskToBeDeletedAsync(leaving);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["who belongs, for whoever runs it"] = Lists(owner.Client, members, leaving.Id),
            ["who is coming, for whoever runs it"] = Lists(owner.Client, attendees, leaving.Id),
            ["somebody else who belongs"] = Lists(other.Client, members, other.Id),
            ["somebody else who is coming"] = Lists(other.Client, attendees, other.Id)
        }, 1)).Should().BeEmpty("their place is held");
    }

    /// <summary>It is on their own list, and that is where they take their answer back.</summary>
    [Fact]
    public async Task Somebody_who_said_they_are_coming_still_opens_the_event()
    {
        var organizer = await MemberAsync();
        var coming = await MemberAsync();
        var passing = await MemberAsync();

        var gathering = await EventAsync(organizer, Words("sunrise"), Street);
        await AnswerAsync(coming, gathering);

        await AskToBeDeletedAsync(organizer);

        (await Opens(coming.Client, $"{Root}/events/{gathering}")()).Should().Be(1);
        (await Lists(coming.Client, $"{Root}/rsvps/mine", gathering)()).Should().Be(1);
        (await coming.Client.DeleteAsync($"{Root}/events/{gathering}/rsvp"))
            .IsSuccessStatusCode.Should().BeTrue("nobody is held to an answer");

        (await Opens(passing.Client, $"{Root}/events/{gathering}")()).Should().Be(0);
        await RefusesAsForNothingAsync(
            passing.Client,
            HttpMethod.Put,
            Root + "/events/{0}/rsvp",
            gathering,
            new { status = "Going", partySize = 1 });
    }

    [Fact]
    public async Task Staff_still_open_the_event_the_series_and_the_organization()
    {
        var founder = await MemberAsync();
        var staff = await StaffAsync();

        var organization = await OrganizationAsync(founder, Words("guild"), Street);
        var gathering = await EventAsync(founder, Words("market"), Street);
        var series = await SeriesAsync(founder, Words("class"));

        await AskToBeDeletedAsync(founder);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the organization"] = Opens(staff.Client, $"{Root}/organizations/{organization}"),
            ["the event"] = Opens(staff.Client, $"{Root}/events/{gathering}"),
            ["the series"] = Opens(staff.Client, $"{Root}/events/series/{series}")
        }, 1)).Should().BeEmpty("a report about them can still be looked into");
    }

    /// <summary>
    /// The erasure takes a member off an event they speak at and a page they are named on. Whoever runs those
    /// saves the whole list at once, so they still read all of it: a list saved without the member would lose
    /// them for good.
    /// </summary>
    [Fact]
    public async Task Their_name_is_off_the_events_and_pages_of_others()
    {
        var host = await MemberAsync();
        var speaker = await MemberAsync();
        var guest = Factory.CreateClient();

        var name = Words("Captain ");
        var organization = await OrganizationAsync(host, Words("divers"), Street);
        var gathering = await EventAsync(host, Words("lecture"), Street);

        await DataAsync(await host.Client.PutAsJsonAsync($"{Root}/organizations/{organization}/leaders", new
        {
            leaders = new[] { new { name, role = "Treasurer", memberUserId = speaker.Id } }
        }, JsonOptions));
        await DataAsync(await host.Client.PutAsJsonAsync($"{Root}/events/{gathering}/speakers", new
        {
            speakers = new[]
            {
                new { name, memberUserId = (Guid?)speaker.Id },
                new { name = "Somebody else", memberUserId = (Guid?)null }
            }
        }, JsonOptions));
        await DataAsync(await host.Client.PutAsJsonAsync($"{Root}/events/{gathering}/agenda", new
        {
            items = new[] { new { title = "The wreck", startOffsetMinutes = 0, speakerName = name } }
        }, JsonOptions));

        await HiddenWhileWaitingAsync(speaker, new Dictionary<string, Func<Task<int>>>
        {
            ["the event"] = Says(guest, $"{Root}/events/{gathering}", name),
            ["the page"] = Says(guest, $"{Root}/organizations/{organization}", name)
        });

        await AskToBeDeletedAsync(speaker);

        (await OtherThanAsync(new Dictionary<string, Func<Task<int>>>
        {
            ["the others who speak"] = Says(guest, $"{Root}/events/{gathering}", "Somebody else"),
            ["what is on"] = Says(guest, $"{Root}/events/{gathering}", "The wreck"),
            ["the event, to whoever runs it"] = Says(host.Client, $"{Root}/events/{gathering}", name),
            ["the page, to whoever runs it"] = Says(host.Client, $"{Root}/organizations/{organization}", name)
        }, 1)).Should().BeEmpty();
    }

    /// <summary>A link that says more than "not found" would tell a stranger that somebody is leaving.</summary>
    [Fact]
    public async Task A_link_answers_as_it_does_for_something_that_was_never_there()
    {
        var founder = await MemberAsync();
        var guest = Factory.CreateClient();

        var organization = await OrganizationAsync(founder, Words("circle"), Street);
        var gathering = await EventAsync(founder, Words("walk"), Street);
        var series = await SeriesAsync(founder, Words("reading"));

        await AskToBeDeletedAsync(founder);

        foreach (var (path, id) in ((string, Guid)[])
        [
            ("organizations/{0}", organization), ("events/{0}", gathering),
            ("events/series/{0}", series), ("events/series/{0}/occurrences", series)
        ])
        {
            await AnswersAsForNothingAsync(guest, $"{Root}/{path}", id);
        }
    }

    // ── Making things ────────────────────────────────────────────────────────────────────────

    private static async Task AnswerAsync(WaitingTestMember person, Guid gathering) =>
        await DataAsync(await person.Client.PutAsJsonAsync(
            $"{Root}/events/{gathering}/rsvp", new { status = "Going", partySize = 1 }, JsonOptions));

    // ── Counting ─────────────────────────────────────────────────────────────────────────────

    private static async Task<int> AroundAsync(HttpClient reader, string number) =>
        (await GetAsync(reader, $"{Root}/area/activity?{Street.Near}")).GetProperty(number).GetInt32();

    private static string ThisWeek()
    {
        var now = DateTimeOffset.UtcNow;

        return string.Create(
            CultureInfo.InvariantCulture, $"from={now:yyyy-MM-dd}T00:00:00Z&to={now.AddDays(7):yyyy-MM-dd}T00:00:00Z");
    }
}
