using System.Net.Http.Json;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Jobs.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Infrastructure.Hosting;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A home, something for sale, a job, a guide or a service is suggested as it is now — 23 Dec 2026.
/// <para>
/// Recommendations shows people a copy of its own. It used to write that copy once, when the thing was published:
/// what was renamed afterwards went on being suggested under its old name, a job that was moved until its old
/// date, and a service that came back after its copy had been cleared away not at all.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class ListingSuggestionsFollowEditsTests : ListingSuggestionsTestBase<CustomWebApplicationFactory>
{
    private const string NewSummary = "Written again by the integration suite.";
    private const string NewTown = "Hill Town";

    public ListingSuggestionsFollowEditsTests(CustomWebApplicationFactory factory) : base(factory) { }

    protected override string Country => "CV";

    // ── What it is called, and what is said of it ───────────────────────────────────────────

    /// <summary>
    /// Newer things go first, and what was edited is no newer for it. The owner of a listing or a job cannot file
    /// it under something else once it is there.
    /// </summary>
    [Theory]
    [InlineData(Homes, "studio")]
    [InlineData(Listings, "bicycles")]
    [InlineData(Jobs, "healthcare")]
    [InlineData(Guides, "housing")]
    [InlineData(Services, "hair-beauty")]
    public async Task What_is_edited_is_suggested_as_it_is_now(string kind, string category)
    {
        var scene = await SceneAsync(kind);
        var before = await PublishedAsync(scene);
        (await SuggestedAsync(scene, before)).Should().BeEquivalentTo(CardOf(before));
        var published = await EntryAsync(before);

        var after = Renamed(before) with { Summary = NewSummary, CityName = NewTown, Category = category };
        await EditAsync(scene, after);

        (await SuggestedAsync(scene, after)).Should().BeEquivalentTo(CardOf(after));
        (await EntryAsync(after)).Should().BeEquivalentTo(
            new { published!.PublishedAt, published.SourceUpdatedAt, published.QualityScore, published.PopularityScore });
    }

    /// <summary>A guide can do without a summary. The others then show how their description begins.</summary>
    [Theory]
    [InlineData(Listings, "One owner, recently serviced.")]
    [InlineData(Jobs, "Full training is given, and the hours are regular.")]
    [InlineData(Guides, null)]
    public async Task What_is_taken_out_is_no_longer_suggested(string kind, string? summary)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene);
        (await SuggestedAsync(scene, thing)).Should().BeEquivalentTo(CardOf(thing));

        await EditAsync(scene, thing with { Summary = null, CityName = null });

        (await SuggestedAsync(scene, thing)).Should().BeEquivalentTo(
            CardOf(thing with { Summary = summary, CityName = null }));
    }

    [Theory]
    [InlineData(Homes)]
    [InlineData(Listings)]
    public async Task A_new_picture_is_suggested_and_one_that_was_removed_is_not(string kind)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene);
        var picture = Guid.NewGuid();
        (await SuggestedAsync(scene, thing))!.MediaReference.Should().NotBeNull().And.NotBe(picture.ToString());

        await SendAsync(scene.Owner.PostAsJsonAsync(
            $"{Page(thing)}/media", new { mediaId = picture, role = "Cover" }, JsonOptions));
        (await SuggestedAsync(scene, thing))!.MediaReference.Should().Be(picture.ToString());

        await SendAsync(scene.Owner.DeleteAsync($"{Page(thing)}/media/{picture}"));
        (await SuggestedAsync(scene, thing))!.MediaReference.Should().BeNull();
    }

    /// <summary>Each of these is a route of its own, beside the one that saves a guide.</summary>
    [Fact]
    public async Task A_guide_is_suggested_as_it_is_after_it_is_filed_elsewhere_translated_or_put_back()
    {
        var scene = await SceneAsync(Guides);
        var guide = await PublishedAsync(scene);
        await EditAsync(scene, Renamed(guide));

        await SendAsync(scene.Owner.PutAsJsonAsync($"{Page(guide)}/category", new { categoryKey = "housing" }, JsonOptions));
        await SendAsync(scene.Owner.PutAsJsonAsync($"{Page(guide)}/language", new { language = "fr" }, JsonOptions));
        (await SuggestedAsync(scene, guide))!.CategoryKey.Should().Be("housing");
        (await EntryAsync(guide))!.LanguageCode.Should().Be("fr");

        await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(guide)}/versions/1/restore", new { }, JsonOptions));
        (await SuggestedAsync(scene, guide)).Should().BeEquivalentTo(CardOf(guide));
        (await EntryAsync(guide))!.LanguageCode.Should().Be("en");
    }

    /// <summary>
    /// An edit does not open anything, and whatever opens it later has to say what became of it meanwhile. The
    /// town is taken out where that can be done.
    /// </summary>
    [Theory]
    [InlineData(Homes, NewTown)]
    [InlineData(Listings, null)]
    [InlineData(Jobs, null)]
    [InlineData(Guides, null)]
    public async Task What_is_edited_while_it_is_hidden_stays_hidden_and_comes_back_as_it_is_then(
        string kind, string? town)
    {
        var scene = await SceneAsync(kind);
        var before = await PublishedAsync(scene);
        (await SuggestedAsync(scene, before)).Should().NotBeNull();

        await DecideAsync(before, ModerationOutcome.HidePendingReview);
        var after = Renamed(before) with { Summary = NewSummary, CityName = town };
        await EditAsync(scene, after);
        (await SuggestedAsync(scene, after)).Should().BeNull();

        await DecideAsync(after, ModerationOutcome.Restore);
        (await SuggestedAsync(scene, after)).Should().BeEquivalentTo(CardOf(after));
    }

    /// <summary>To somebody who began to look for things like it after it was published.</summary>
    [Fact]
    public async Task An_edit_is_not_news_to_a_saved_search()
    {
        var scene = await SceneAsync(Listings);
        var listing = await PublishedAsync(scene);
        await Factory.DrainOutboxAsync();
        await WatchAsync(scene.Stranger);

        await EditAsync(scene, Renamed(listing));
        var other = await PublishedAsync(scene);

        (await AlertsAsync(scene.Stranger)).Should().Equal(other.Title);
    }

    // ── When a job closes ───────────────────────────────────────────────────────────────────

    /// <summary>Simple jobs close when the work is over, so moving the work moves that too.</summary>
    [Theory]
    [InlineData(3)]
    [InlineData(30)]
    public async Task A_job_that_is_moved_is_suggested_and_remembered_until_its_new_date(int startsInDays)
    {
        var scene = await SceneAsync(Jobs);
        var job = await PublishedAsync(scene);
        (await RememberedAsync(job)).Should().ContainSingle().Which.SubjectMoment.Should().Be(await ClosesAsync(scene, job));

        var (moved, renamed) = (Moved(scene, startsInDays), Renamed(job));
        await EditAsync(moved, renamed);

        var closes = await ClosesAsync(scene, job);
        closes.Should().Be(new DateTimeOffset(moved.WorkStarts.AddDays(2), TimeOnly.MinValue, TimeSpan.Zero));
        (await SuggestedAsync(scene, job)).Should().NotBeNull();
        (await EntryAsync(job))!.ExpiresAt.Should().Be(closes);
        (await RememberedAsync(job)).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new { SubjectMoment = closes, SubjectTitle = renamed.Title });
    }

    /// <summary>
    /// People are reminded a day before. A job that is brought forward so far that there is no such day left has
    /// no reminder, and gets one when it is put off again: nobody has heard it yet.
    /// </summary>
    [Fact]
    public async Task A_job_that_is_brought_forward_and_then_put_off_is_remembered_for_its_new_date()
    {
        var scene = await SceneAsync(Jobs);
        var job = await PublishedAsync(scene);

        await EditAsync(Moved(scene, startsInDays: -1), job);
        await Factory.DrainOutboxAsync();
        (await RememberedAsync(job)).Should().BeEmpty();

        await EditAsync(Moved(scene, startsInDays: 14), job);
        await Factory.DrainOutboxAsync();
        (await RememberedAsync(job)).Should().ContainSingle()
            .Which.SubjectMoment.Should().Be(await ClosesAsync(scene, job));
    }

    /// <summary>Its employer can still correct what it says. Nobody is told that it is about to close.</summary>
    [Fact]
    public async Task A_job_that_is_filled_is_neither_suggested_nor_remembered_when_it_is_moved()
    {
        var scene = await SceneAsync(Jobs) with { WorkStarts = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1) };
        var job = await PublishedAsync(scene);
        (await SuggestedAsync(scene, job)).Should().NotBeNull();
        await SendAsync(scene.Owner.PostAsJsonAsync($"{Page(job)}/close", new { outcome = "filled" }, JsonOptions));

        await EditAsync(Moved(scene, startsInDays: 14), Renamed(job));

        (await SuggestedAsync(scene, job)).Should().BeNull();
        (await RememberedAsync(job)).Should().BeEmpty();
    }

    /// <summary>An employer can remove a job that is still open, without closing it first.</summary>
    [Fact]
    public async Task A_job_that_is_removed_is_neither_suggested_nor_remembered()
    {
        var scene = await SceneAsync(Jobs);
        var job = await PublishedAsync(scene);
        (await SuggestedAsync(scene, job)).Should().NotBeNull();
        (await RememberedAsync(job)).Should().ContainSingle();

        await SendAsync(scene.Owner.PostAsync($"{Page(job)}/archive", content: null));

        (await SuggestedAsync(scene, job)).Should().BeNull();
        (await RememberedAsync(job)).Should().BeEmpty();
    }

    // ── When a service comes back ───────────────────────────────────────────────────────────

    /// <summary>
    /// A service is announced as published once. Its copy is cleared away when it has been gone for two months, so
    /// everything a card shows has to come again when it opens. It is no newer for having been away.
    /// </summary>
    [Theory]
    [InlineData("closed by its owner")]
    [InlineData("suspended by staff")]
    public async Task A_service_that_was_away_for_months_is_suggested_again(string how)
    {
        var scene = await SceneAsync(Services);
        var service = await PublishedAsync(scene);
        (await SuggestedAsync(scene, service)).Should().NotBeNull();
        var before = (await EntryAsync(service))!;
        var left = DateTimeOffset.UtcNow;

        await (how == "closed by its owner"
            ? MoveAsync(scene, service, "Closed")
            : DecideAsync(service, ModerationOutcome.HidePendingReview));
        (await SuggestedAsync(scene, service)).Should().BeNull();
        await ClearAwayAsync(service);

        await (how == "closed by its owner"
            ? MoveAsync(scene, service, "Active")
            : DecideAsync(service, ModerationOutcome.Restore));
        (await SuggestedAsync(scene, service)).Should().BeEquivalentTo(CardOf(service));

        var after = (await EntryAsync(service))!;
        after.PublishedAt.Should().BeBefore(left).And.BeCloseTo(before.PublishedAt!.Value, TimeSpan.FromSeconds(1));
        after.SourceUpdatedAt.Should().BeBefore(left).And.BeCloseTo(before.SourceUpdatedAt!.Value, TimeSpan.FromSeconds(1));
        after.Should().BeEquivalentTo(
            new { before.OwnerUserId, before.Visibility, before.QualityScore, before.PopularityScore });
        after.Attributes.Select(tag => tag.Key).Should().BeEquivalentTo(before.Attributes.Select(tag => tag.Key));
    }

    /// <summary>What people said of it still counts when it comes back.</summary>
    [Fact]
    public async Task A_service_that_is_renamed_while_it_is_closed_comes_back_under_its_new_name()
    {
        var scene = await SceneAsync(Services);
        var service = await PublishedAsync(scene);
        await ReviewAsync(service);
        (await SuggestedAsync(scene, service)).Should().NotBeNull();
        var reviewed = (await EntryAsync(service))!;

        await MoveAsync(scene, service, "Closed");
        var renamed = Renamed(service);
        await EditAsync(scene, renamed);
        (await SuggestedAsync(scene, service)).Should().BeNull();

        await MoveAsync(scene, service, "Active");
        (await SuggestedAsync(scene, service)).Should().BeEquivalentTo(CardOf(renamed));
        (await EntryAsync(service)).Should().BeEquivalentTo(
            new { reviewed.QualityScore, reviewed.EngagementCount, reviewed.SourceUpdatedAt });
    }

    /// <summary>A service that pauses is still suggested, so what it is called has to be right.</summary>
    [Fact]
    public async Task A_service_that_is_renamed_while_it_is_paused_is_suggested_under_its_new_name()
    {
        var scene = await SceneAsync(Services);
        var service = await PublishedAsync(scene);
        await MoveAsync(scene, service, "Paused");
        (await SuggestedAsync(scene, service)).Should().NotBeNull();

        await EditAsync(scene, Renamed(service));

        (await SuggestedAsync(scene, service)).Should().BeEquivalentTo(CardOf(Renamed(service)));
    }

    /// <summary>
    /// Suggestions are looked for in a country. This asks the new one and not the old: a page with few things to show
    /// is filled up from elsewhere.
    /// </summary>
    [Fact]
    public async Task A_service_that_moves_to_another_country_is_suggested_there()
    {
        var scene = await SceneAsync(Services);
        var service = await PublishedAsync(scene);
        (await SuggestedAsync(scene, service))!.Location!.CountryCode.Should().Be(Country);

        await SendAsync(scene.Owner.PatchAsJsonAsync($"{Page(service)}/details", new { countryCode = "SZ" }, JsonOptions));

        (await SuggestionsAsync(scene, Services, "SZ"))
            .Should().ContainSingle(item => item.TargetId == service.Id)
            .Which.Location!.CountryCode.Should().Be("SZ");
    }

    // ── What was sent before ────────────────────────────────────────────────────────────────

    /// <summary>
    /// A message that was waiting when this was deployed carries none of what a card shows. Read as "it has none",
    /// it would empty the card.
    /// </summary>
    [Theory]
    [InlineData(Homes)]
    [InlineData(Listings)]
    [InlineData(Jobs)]
    [InlineData(Guides)]
    [InlineData(Services)]
    public async Task A_message_from_before_leaves_the_suggestion_as_it_is(string kind)
    {
        var scene = await SceneAsync(kind);
        var thing = await PublishedAsync(scene);
        (await SuggestedAsync(scene, thing)).Should().NotBeNull();
        var before = (await EntryAsync(thing))!;

        await Factory.PublishFactsAsync(SentBefore(thing));

        (await SuggestedAsync(scene, thing)).Should().BeEquivalentTo(CardOf(thing));
        (await EntryAsync(thing)).Should().BeEquivalentTo(new { before.MediaReference, before.LanguageCode, before.ExpiresAt });
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private static Thing Renamed(Thing thing) => thing with { Title = $"Renamed {thing.Id:N}" };

    /// <summary>The same employer, whose work now starts that many days from today.</summary>
    private static Scene Moved(Scene scene, int startsInDays) =>
        scene with { WorkStarts = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(startsInDays) };

    /// <summary>What other people see of it. A service is suggested by its name, its category and its country.</summary>
    private object CardOf(Thing thing) => thing.Kind == Services
        ? new
        {
            thing.Title,
            Summary = (string?)null,
            CategoryKey = thing.Category,
            Location = new { CountryCode = Country, CityName = (string?)null }
        }
        : new
        {
            thing.Title,
            thing.Summary,
            CategoryKey = thing.Category,
            Location = new { CountryCode = Country, thing.CityName }
        };

    /// <summary>Its owner opens the editor, changes what it says and saves.</summary>
    private async Task EditAsync(Scene scene, Thing thing)
    {
        if (thing.Kind == Homes)
        {
            await SendAsync(scene.Owner.PatchAsJsonAsync(
                Page(thing),
                new { thing.Title, thing.Summary, thing.CityName, accommodationTypeKey = thing.Category },
                JsonOptions));

            return;
        }

        await ShowAsync(scene, thing, "Public");

        if (thing.Kind == Guides)
        {
            await SendAsync(scene.Owner.PutAsJsonAsync(
                $"{Page(thing)}/category", new { categoryKey = thing.Category }, JsonOptions));
        }
    }

    /// <summary>When the job says it closes.</summary>
    private static async Task<DateTimeOffset> ClosesAsync(Scene scene, Thing job) =>
        (await SendAsync(scene.Stranger.GetAsync(Page(job)))).GetProperty("closingAt").GetDateTimeOffset();

    /// <summary>The reminders that wait for it.</summary>
    private async Task<IReadOnlyList<AutomationSubjectHorizon>> RememberedAsync(Thing job)
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        var reminders = await scope.ServiceProvider
            .GetRequiredService<IAutomationSubjectHorizonRepository>()
            .ListForSubjectAsync(job.Id);

        return [.. reminders.Where(reminder => reminder.Status == AutomationOccurrenceStatus.Pending)];
    }

    /// <summary>Two months go by.</summary>
    private async Task ClearAwayAsync(Thing thing)
    {
        var then = DateTimeOffset.UtcNow.AddDays(-61);

        (await Factory.ReadAsync(database => database.Set<RecommendationCandidate>()
                .Where(entry => entry.Target.TargetId == thing.Id)
                .ExecuteUpdateAsync(row => row.SetProperty(entry => entry.ModifiedAt, then))))
            .Should().Be(1);

        await Factory.Services.GetServices<IHostedService>().OfType<CandidatePruningSweep>().Single().RunOnceAsync();

        (await EntryAsync(thing)).Should().BeNull();
    }

    private static IIntegrationEvent[] SentBefore(Thing thing)
    {
        var now = DateTimeOffset.UtcNow;

        return thing.Kind switch
        {
            Homes =>
            [
                new HousingUpdatedIntegrationEvent
                {
                    ListingId = thing.Id,
                    LandlordId = Guid.NewGuid(),
                    ChangedFields = ["Title"],
                    IsRentDisclosed = true,
                    ChangedAt = now,
                    IsListedPublicly = true
                }
            ],
            Listings =>
            [
                new ListingUpdatedIntegrationEvent
                {
                    ListingId = thing.Id,
                    SellerId = Guid.NewGuid(),
                    ChangedFields = ["title"],
                    ChangedAt = now,
                    IsListedPublicly = true
                }
            ],
            Jobs =>
            [
                new JobUpdatedIntegrationEvent
                {
                    JobId = thing.Id,
                    EmployerId = Guid.NewGuid(),
                    ChangedFields = ["title"],
                    ChangedAt = now,
                    IsListedPublicly = true
                }
            ],
            Guides =>
            [
                new GuideUpdatedIntegrationEvent
                {
                    GuideId = thing.Id, ChangedFields = ["title"], ChangedAt = now, IsListedPublicly = true
                }
            ],
            _ =>
            [
                new ProviderUpdatedIntegrationEvent
                {
                    ProviderId = thing.Id, ChangedFields = ["name"], ChangedAt = now
                },
                new ProviderStatusChangedIntegrationEvent
                {
                    ProviderId = thing.Id, PreviousStatus = "Paused", CurrentStatus = "Active", ChangedAt = now
                }
            ]
        };
    }
}
