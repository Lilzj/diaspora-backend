using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Platform.Messaging;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The rule of <see cref="ListingSuggestionsFollowEditsTests"/> for organizations, and for the picture of an event:
/// they are suggested as they are now — 24 Dec 2026.
/// <para>
/// Nothing said that an organization had been edited. One that was renamed, that moved or that had another logo went on
/// being suggested as it was on the day it was published. The new picture of an event was suggested after the event's
/// next edit, and not before.
/// </para>
/// <para>
/// Whom an event is suggested to follows its edits since 25 Dec 2026. One that was not free any more went on being
/// suggested to people who look for what is free.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class CommunityLifeSuggestionsFollowEditsTests
    : ListingSuggestionsTestBase<CustomWebApplicationFactory>
{
    private const string AnotherCountry = "GY";

    public CommunityLifeSuggestionsFollowEditsTests(CustomWebApplicationFactory factory) : base(factory) { }

    protected override string Country => "BZ";

    // ── What an organization says of itself ─────────────────────────────────────────────────

    /// <summary>
    /// One at a time, because each of them is announced apart, and several at once. Newer things go first, and what was
    /// edited is no newer for it.
    /// </summary>
    [Theory]
    [InlineData("its name")]
    [InlineData("its summary")]
    [InlineData("its type")]
    [InlineData("its town")]
    [InlineData("no town")]
    [InlineData("several things")]
    public async Task What_is_edited_of_an_organization_is_suggested_as_it_is_now(string what)
    {
        var scene = await SceneAsync(Organizations);
        var organization = await PublishedAsync(scene);
        var shown = (await SuggestedAsync(scene, organization))!;
        shown.MediaReference.Should().NotBeNull("the logo has to be there to be kept");
        var published = (await EntryAsync(organization))!;

        var (edit, expected) = Edited(shown, what);
        await EditAsync(scene, organization, edit);

        (await SuggestedAsync(scene, organization)).Should().BeEquivalentTo(CardOf(expected));
        (await EntryAsync(organization)).Should().BeEquivalentTo(new
        {
            published.PublishedAt,
            published.SourceUpdatedAt,
            published.OwnerUserId,
            published.QualityScore,
            published.PopularityScore
        });
    }

    /// <summary>
    /// Suggestions are looked for in a country. This asks the new one and not the old: a page with few things to show
    /// is filled up from elsewhere.
    /// </summary>
    [Fact]
    public async Task An_organization_that_moves_to_another_country_is_suggested_there()
    {
        var scene = await SceneAsync(Organizations);
        var organization = await PublishedAsync(scene);
        (await SuggestedAsync(scene, organization))!.Location!.CountryCode.Should().Be(Country);

        await EditAsync(scene, organization, new { countryCode = AnotherCountry });

        (await SuggestionsAsync(scene, Organizations, AnotherCountry))
            .Should().ContainSingle(item => item.TargetId == organization.Id)
            .Which.Location!.CountryCode.Should().Be(AnotherCountry);
    }

    /// <summary>
    /// People who take an interest in student societies, or in what is said in French, are suggested more of the same.
    /// This one is for members only. Whoever is signed in can find it, so its edits are said as well.
    /// </summary>
    [Fact]
    public async Task An_organization_is_matched_by_the_type_and_the_languages_that_it_has_now()
    {
        var scene = await SceneAsync(Organizations);
        var organization = await PublishedAsync(scene, "MembersOnly");
        await EditAsync(scene, organization, new { languages = new[] { "English", "Wolof" } });
        (await MatchedByAsync(organization)).Should().BeEquivalentTo(organization.Category, "english", "wolof");

        await EditAsync(
            scene, organization, new { organizationTypeKey = "student-society", languages = new[] { "French" } });

        (await MatchedByAsync(organization)).Should().BeEquivalentTo("student-society", "french");
    }

    // ── Whom an event is suggested to ───────────────────────────────────────────────────────

    /// <summary>
    /// And by what it was before, once that edit is taken back. Neither makes it any newer.
    /// </summary>
    [Theory]
    [InlineData("its category", "student", "volunteer", "inperson", "free")]
    [InlineData("not free", "cultural", "inperson")]
    [InlineData("for families", "cultural", "inperson", "free", "family-friendly")]
    [InlineData("for children", "cultural", "inperson", "free", "family-friendly", "child-friendly")]
    [InlineData("for students", "cultural", "inperson", "free", "student-focused")]
    [InlineData("online", "cultural", "online", "free")]
    [InlineData("several things", "student", "volunteer", "inperson", "student-focused")]
    public async Task An_event_is_matched_by_what_it_is_now(string what, params string[] now)
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        string[] before = ["cultural", "inperson", "free"];
        (await MatchedByAsync(gathering)).Should().BeEquivalentTo(before);
        var published = (await EntryAsync(gathering))!;

        await ChangeAsync(scene, gathering, what);
        (await MatchedByAsync(gathering)).Should().BeEquivalentTo(now);

        await ChangeAsync(scene, gathering, what, back: true);
        (await MatchedByAsync(gathering)).Should().BeEquivalentTo(before);

        (await EntryAsync(gathering)).Should().BeEquivalentTo(
            new { published.PublishedAt, published.SourceUpdatedAt, published.IsActive });
    }

    [Fact]
    public async Task Whoever_looks_for_what_is_free_is_matched_with_an_event_only_while_it_is()
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        await LookForAsync(scene.Stranger, "free");
        (await MatchesInterestsAsync(scene, gathering)).Should().BeTrue();

        await EditAsync(scene, gathering, new { isFree = false });
        (await MatchesInterestsAsync(scene, gathering)).Should().BeFalse();
        (await MatchesInterestsAsync(scene, scene.Beside!)).Should().BeTrue("that one is still free");

        await EditAsync(scene, gathering, new { isFree = true });
        (await MatchesInterestsAsync(scene, gathering)).Should().BeTrue();
    }

    /// <summary>
    /// Such a message can still be waiting when a new version starts. It says what the card shows, and that it does not
    /// say more is no reason to match the event by nothing.
    /// </summary>
    [Fact]
    public async Task A_message_from_before_an_edit_said_it_leaves_what_an_event_is_matched_by()
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        var before = (await MatchedByAsync(gathering)).ToList();
        before.Should().NotBeEmpty();
        var card = (await EntryAsync(gathering))!;

        await SayAsync(new EventUpdatedIntegrationEvent
        {
            CommunityEventId = gathering.Id,
            Title = "Renamed by an older version",
            Slug = card.Slug!,
            StartsAt = card.ExpiresAt!.Value.AddHours(-3),
            EndsAt = card.ExpiresAt.Value,
            TimeZoneId = "UTC",
            IsMaterialChange = false,
            AffectedAttendeeCount = 0,
            UpdatedAt = DateTimeOffset.UtcNow,
            IsListedPublicly = true,
            CategoryKey = card.CategoryKey,
            CountryCode = Country
        });

        (await MatchedByAsync(gathering)).Should().BeEquivalentTo(before);
        (await EntryAsync(gathering))!.Title.Should().Be("Renamed by an older version");
    }

    // ── Pictures ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_organization_is_suggested_with_the_logo_that_it_has_now()
    {
        var scene = await SceneAsync(Organizations);
        var organization = await PublishedAsync(scene);
        var logo = Guid.NewGuid();
        (await SuggestedAsync(scene, organization))!.MediaReference.Should().NotBeNull();

        await AddPictureAsync(scene, organization, logo, "Logo");
        await ShouldBeShownWithAsync(scene, organization, logo);

        await AddPictureAsync(scene, organization, Guid.NewGuid(), "Cover");
        await ShouldBeShownWithAsync(scene, organization, logo);

        await RemovePictureAsync(scene, organization, logo);
        await ShouldBeShownWithAsync(scene, organization, picture: null);
    }

    /// <summary>
    /// The first picture of the gallery stands in for a cover that is not there, and the one that was added after it is
    /// next. A new picture makes an event no newer.
    /// </summary>
    [Fact]
    public async Task An_event_is_suggested_with_the_picture_that_it_has_now()
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        var (cover, first) = (Guid.NewGuid(), Guid.NewGuid());

        // They are read back in the order of their ids, so the one that is added last has the lower id here.
        Guid[] later = [.. new[] { Guid.NewGuid(), Guid.NewGuid() }.OrderDescending()];
        (await SuggestedAsync(scene, gathering))!.MediaReference.Should().NotBeNull();
        var published = (await EntryAsync(gathering))!;

        await AddPictureAsync(scene, gathering, cover, "Cover");
        await ShouldBeShownWithAsync(scene, gathering, cover);

        await AddPictureAsync(scene, gathering, first, "Gallery");
        await AddPictureAsync(scene, gathering, later[0], "Gallery");
        await ShouldBeShownWithAsync(scene, gathering, cover);

        await RemovePictureAsync(scene, gathering, cover);
        await ShouldBeShownWithAsync(scene, gathering, first);

        await RemovePictureAsync(scene, gathering, first);
        await AddPictureAsync(scene, gathering, later[1], "Gallery");
        await ShouldBeShownWithAsync(scene, gathering, later[0]);

        await RemovePictureAsync(scene, gathering, later[0]);
        await RemovePictureAsync(scene, gathering, later[1]);
        await ShouldBeShownWithAsync(scene, gathering, picture: null);

        await AddPictureAsync(scene, gathering, first, "Gallery");
        await ShouldBeShownWithAsync(scene, gathering, first);

        (await EntryAsync(gathering)).Should().BeEquivalentTo(new
        {
            published.Title,
            published.Summary,
            published.Slug,
            published.CategoryKey,
            published.CityName,
            published.PublishedAt,
            published.SourceUpdatedAt,
            published.ExpiresAt
        });
    }

    // ── While nobody can find it ────────────────────────────────────────────────────────────

    /// <summary>
    /// An edit opens nothing. The words that are written while nobody can find an organization stay in it until they
    /// can, and whatever opens it has to say what became of it meanwhile.
    /// </summary>
    [Theory]
    [InlineData("still a draft")]
    [InlineData("made private")]
    [InlineData("made unlisted")]
    [InlineData("made private by the same edit")]
    [InlineData("hidden by staff")]
    public async Task What_an_organization_writes_while_nobody_can_find_it_is_said_once_they_can(string how)
    {
        var scene = await SceneAsync(Organizations);
        var organization = how == "still a draft" ? await DraftAsync(scene) : await PublishedAsync(scene);
        (await SuggestedAsync(scene, organization) is null).Should().Be(how == "still a draft");

        await CloseAsync(scene, organization, how);
        await Factory.DrainOutboxAsync();

        var (name, logo) = ($"Renamed {organization.Id:N}", Guid.NewGuid());
        await EditAsync(
            scene,
            organization,
            how == "made private by the same edit" ? new { name, visibility = "Private" } : new { name });
        await AddPictureAsync(scene, organization, logo, "Logo");

        (await Factory.UndeliveredAboutAsync(organization.Id))
            .Should().NotContain(message => message.Contains(name, StringComparison.Ordinal));
        (await SuggestedAsync(scene, organization)).Should().BeNull();

        await OpenAsync(scene, organization, how);

        (await SuggestedAsync(scene, organization)).Should().BeEquivalentTo(
            new { Title = name, MediaReference = logo.ToString() });
    }

    /// <summary>Whoever takes in pictures hears of every one. Nobody else hears of this one yet.</summary>
    [Theory]
    [InlineData("made unlisted")]
    [InlineData("hidden by staff")]
    public async Task The_new_picture_of_an_event_that_not_everybody_can_find_is_said_once_they_can(string how)
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();

        await CloseAsync(scene, gathering, how);
        await Factory.DrainOutboxAsync();

        var cover = Guid.NewGuid();
        await AddPictureAsync(scene, gathering, cover, "Cover");

        (await Factory.PendingOutboxAsync(limit: 1_000))
            .Where(message => message.Payload.Contains(gathering.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => message.EventType.Split('.')[^1])
            .Should().Equal(nameof(CommunityLifeMediaAttachedIntegrationEvent));
        (await SuggestedAsync(scene, gathering)).Should().BeNull();

        await OpenAsync(scene, gathering, how);

        await ShouldBeShownWithAsync(scene, gathering, cover);
    }

    /// <summary>The edit is announced, because it concerns whoever is coming. What the event is now is left out.</summary>
    [Theory]
    [InlineData("made unlisted")]
    [InlineData("hidden by staff")]
    public async Task What_an_event_that_not_everybody_can_find_is_matched_by_is_said_once_they_can(string how)
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        var before = await MatchedByAsync(gathering);

        await CloseAsync(scene, gathering, how);
        await Factory.DrainOutboxAsync();
        await ChangeAsync(scene, gathering, "several things");

        var said = (await Factory.PendingOutboxAsync(limit: 1_000))
            .Where(message => message.EventType.EndsWith(
                    nameof(EventUpdatedIntegrationEvent), StringComparison.Ordinal)
                && message.Payload.Contains(gathering.Id.ToString(), StringComparison.OrdinalIgnoreCase))
            .Select(message => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(message.Payload)!)
            .ToList();
        said.Should().NotBeEmpty();
        said.SelectMany(message => message)
            .Where(field => field.Value.ValueKind != JsonValueKind.Null)
            .Select(field => field.Key)
            .Should().Contain("Title").And.NotContain(
                ["Facets", "AttendanceMode", "IsFree", "IsFamilyFriendly", "IsChildFriendly", "IsStudentFocused"]);
        (await MatchedByAsync(gathering)).Should().BeEquivalentTo(before);
        (await SuggestedAsync(scene, gathering)).Should().BeNull();

        await OpenAsync(scene, gathering, how);

        (await MatchedByAsync(gathering)).Should().BeEquivalentTo("student", "volunteer", "inperson", "student-focused");
        (await SuggestedAsync(scene, gathering)).Should().NotBeNull();
    }

    // ── Who hears of it ─────────────────────────────────────────────────────────────────────

    /// <summary>Not whoever runs it, not somebody who belongs to it, and not somebody who does not.</summary>
    [Fact]
    public async Task An_edit_of_an_organization_is_news_to_nobody()
    {
        var scene = await SceneAsync(Organizations);
        var organization = await PublishedAsync(scene);
        var member = await PersonAsync();
        await SendAsync(member.PostAsJsonAsync($"{Page(organization)}/members", new { }, JsonOptions));
        HttpClient[] people = [scene.Owner, member, scene.Stranger];
        var before = await NoticesAsync(people);
        before.Should().NotBeEmpty("they have heard of other things");

        await EditAsync(
            scene,
            organization,
            new { name = $"Renamed {organization.Id:N}", organizationTypeKey = "charity", cityName = "Hill Town" });
        await AddPictureAsync(scene, organization, Guid.NewGuid(), "Logo");

        (await NoticesAsync(people)).Should().Equal(before);
    }

    /// <summary>
    /// Not whoever runs it, and not somebody who is coming. Nor is it to somebody who asked to be told whenever an event
    /// changes, which an edit is.
    /// </summary>
    [Fact]
    public async Task A_new_picture_of_an_event_is_news_to_nobody()
    {
        var scene = await SceneAsync(Events);
        var gathering = await PublishedAsync(scene);
        var attendee = await PersonAsync();
        await SendAsync(attendee.PutAsJsonAsync(
            $"{Page(gathering)}/rsvp", new { status = "Going", partySize = 1 }, JsonOptions));
        await TellOfChangesAsync(scene.Stranger);
        HttpClient[] people = [scene.Owner, attendee, scene.Stranger];
        var before = await NoticesAsync(people);

        await AddPictureAsync(scene, gathering, Guid.NewGuid(), "Cover");
        (await NoticesAsync(people)).Should().Equal(before);

        await EditAsync(scene, gathering, new { summary = "Now with music." });
        (await NoticesAsync(people)).Should().HaveCount(before.Count + 1);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>One edit, and what is suggested after it: that, and otherwise the same.</summary>
    private static (object Edit, RecommendationShape Expected) Edited(RecommendationShape shown, string what)
    {
        const string name = "The Hill Town Association";
        const string summary = "Written again by the integration suite.";
        const string town = "Hill Town";
        const string type = "student-society";

        return what switch
        {
            "its name" => (new { name }, shown with { Title = name }),
            "its summary" => (new { summary }, shown with { Summary = summary }),
            "its type" => (new { organizationTypeKey = type }, shown with { CategoryKey = type }),
            "its town" => (
                new { cityName = town }, shown with { Location = shown.Location! with { CityName = town } }),
            "no town" => (
                new { cityName = "" }, shown with { Location = shown.Location! with { CityName = null } }),
            "several things" => (
                new { name, summary, organizationTypeKey = type, cityName = town },
                shown with
                {
                    Title = name,
                    Summary = summary,
                    CategoryKey = type,
                    Location = shown.Location! with { CityName = town }
                }),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Nobody edits this here.")
        };
    }

    /// <summary>What a suggestion says of something, and not where on the page it is.</summary>
    private static object CardOf(RecommendationShape shown) => new
    {
        shown.Title,
        shown.Summary,
        shown.Slug,
        shown.MediaReference,
        shown.CategoryKey,
        shown.Location
    };

    private static async Task EditAsync(Scene scene, Thing thing, object edit) =>
        await SendAsync(scene.Owner.PatchAsJsonAsync(Page(thing), edit, JsonOptions));

    /// <summary>One change of whom an event is for, or the same taken back.</summary>
    private Task ChangeAsync(Scene scene, Thing gathering, string what, bool back = false)
    {
        var categoryKey = back ? gathering.Category : "workshop";

        return what switch
        {
            "its category" => EditAsync(scene, gathering, new { categoryKey }),
            "not free" => EditAsync(scene, gathering, new { isFree = back }),
            "for families" => EditAsync(scene, gathering, new { isFamilyFriendly = !back }),
            "for children" when back => EditAsync(
                scene, gathering, new { isChildFriendly = false, isFamilyFriendly = false }),
            "for children" => EditAsync(scene, gathering, new { isChildFriendly = true }),
            "for students" => EditAsync(scene, gathering, new { isStudentFocused = !back }),
            "several things" => EditAsync(
                scene, gathering, new { categoryKey, isFree = back, isStudentFocused = !back }),
            "online" when back => RelocateAsync(
                scene, gathering, "InPerson", new { name = "Community Hall", addressLine1 = "1 High Street" }),
            "online" => RelocateAsync(
                scene, gathering, "Online", new { onlineUrl = "https://meet.example.org/gathering" }),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Nobody changes this here.")
        };
    }

    private async Task RelocateAsync(Scene scene, Thing gathering, string attendanceMode, object venue) =>
        await SendAsync(scene.Owner.PostAsJsonAsync(
            $"{Page(gathering)}/location",
            new { countryCode = Country, gathering.CityName, attendanceMode, venue },
            JsonOptions));

    /// <summary>This person has looked for it often enough that their suggestions are their own.</summary>
    private static async Task LookForAsync(HttpClient person, string tag)
    {
        var signals = Enumerable.Repeat(new { kind = "Searched", key = tag, keyKind = "Tag" }, 8);

        await SendAsync(person.PostAsJsonAsync("/api/v1/recommendations/signals", new { signals }, JsonOptions));
        await SendAsync(person.PostAsync("/api/v1/recommendations/profile/refresh", content: null));
    }

    /// <summary>Whether what the stranger is interested in is a reason why it is suggested to them.</summary>
    private async Task<bool> MatchesInterestsAsync(Scene scene, Thing thing) =>
        (await SuggestedAsync(scene, thing))!.Contributions.Exists(
            contribution => contribution.StrategyKey == "interest-match" && contribution.WeightedScore > 0);

    /// <summary>Hands a message to the outbox, as a version that is gone would have.</summary>
    private async Task SayAsync(IIntegrationEvent message)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(message);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private static async Task AddPictureAsync(Scene scene, Thing thing, Guid mediaId, string role) =>
        await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(thing)}/media", new { mediaId, role }, JsonOptions));

    private static async Task RemovePictureAsync(Scene scene, Thing thing, Guid mediaId) =>
        await SendAsync(scene.Owner.DeleteAsync($"{Page(thing)}/media/{mediaId}"));

    private Task CloseAsync(Scene scene, Thing thing, string how) => how switch
    {
        "made private" => EditAsync(scene, thing, new { visibility = "Private" }),
        "made unlisted" => EditAsync(scene, thing, new { visibility = "Unlisted" }),
        "hidden by staff" => DecideAsync(thing, ModerationOutcome.HidePendingReview),
        _ => Task.CompletedTask
    };

    private Task OpenAsync(Scene scene, Thing thing, string how) => how switch
    {
        "still a draft" => PublishAsync(scene, thing),
        "hidden by staff" => DecideAsync(thing, ModerationOutcome.Restore),
        _ => EditAsync(scene, thing, new { visibility = "Public" })
    };

    /// <summary>Whoever is suggested it sees the picture that whoever searches for it does.</summary>
    private async Task ShouldBeShownWithAsync(Scene scene, Thing thing, Guid? picture)
    {
        var found = (await SendAsync(scene.Stranger.GetAsync(
                $"/api/v1/community-life/{thing.Kind}?q={Uri.EscapeDataString(thing.Title)}")))
            .GetProperty("items").EnumerateArray()
            .Single(row => row.GetProperty(IdField(thing)).GetGuid() == thing.Id);
        var field = thing.Kind == Organizations ? "logoMediaId" : "coverMediaId";

        (found.TryGetProperty(field, out var shown) ? shown.GetString() : null).Should().Be(picture?.ToString());
        (await SuggestedAsync(scene, thing))!.MediaReference.Should().Be(picture?.ToString());
    }

    /// <summary>What the interests of a member are compared with.</summary>
    private async Task<IEnumerable<string>> MatchedByAsync(Thing thing)
    {
        await Factory.DrainOutboxAsync();

        return (await EntryAsync(thing))!.Attributes.Select(attribute => attribute.Key);
    }

    /// <summary>Everything in the inboxes of these people, once every message has arrived.</summary>
    private async Task<IReadOnlyList<Guid>> NoticesAsync(IEnumerable<HttpClient> people)
    {
        await Factory.DrainOutboxAsync();

        var notices = new List<Guid>();

        foreach (var person in people)
        {
            var page = await SendAsync(person.GetAsync("/api/v1/notifications?limit=50"));

            notices.AddRange(
                page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("id").GetGuid()));
        }

        return notices;
    }

    /// <summary>
    /// From now on, this person is told whenever an event that everybody can find changes. Publishing one says that it
    /// changed as well, so what was said before has to arrive first.
    /// </summary>
    private async Task TellOfChangesAsync(HttpClient person)
    {
        await Factory.DrainOutboxAsync();

        await SendAsync(person.PostAsJsonAsync(
            "/api/v1/automations",
            new
            {
                name = "Whatever changes",
                trigger = new { key = "event.updated" },
                conditions = Array.Empty<object>(),
                actions = new[] { new { key = "notify.self" } },
                status = "ACTIVE",
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions));
    }
}
