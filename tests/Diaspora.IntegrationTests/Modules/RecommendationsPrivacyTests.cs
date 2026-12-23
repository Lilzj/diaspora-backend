using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.IntegrationTests.Recommendations;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.Feedback;
using Diaspora.Modules.Recommendations.Domain.Identifiers;
using Diaspora.Modules.Recommendations.Domain.Preferences;
using Diaspora.Modules.Recommendations.Domain.Profiles;
using Diaspora.Modules.Recommendations.Domain.Sets;
using Diaspora.Modules.Recommendations.Domain.Signals;
using Diaspora.Modules.Recommendations.Domain.ValueObjects;
using Diaspora.Modules.Recommendations.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Recommendations — 21 Dec 2026.
/// <para>
/// Everything learned about a member to recommend things to them goes: signals, profile, settings,
/// feedback and the pages they were shown — the pages purged, because a set is soft-deletable and a
/// remove only ever hid it. The candidates that mirror the member's own content stay for the module
/// that owns that content to retire (owner's decision R1), and go once it has (23 Dec 2026). And the
/// retention sweep, which hid the same thousand sets on every pass while its summary said it deleted
/// them, now removes them.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class RecommendationsPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Recommendations";
    private const string Root = "/api/v1/recommendations";

    private const string SignalsDataSet = "activity signals";
    private const string ProfileDataSet = "what your suggestions are based on";
    private const string SettingsDataSet = "your choices about suggestions";
    private const string FeedbackDataSet = "recommendation feedback";
    private const string SetsDataSet = "recommendations shown";
    private const string WithdrawnDataSet = "copies of your pages that are no longer shown";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public RecommendationsPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_deletes_what_was_learned_about_the_member_and_leaves_candidates_and_others_alone()
    {
        var member = await SeedAsync();
        var other = await SeedAsync();

        var before = await HeldAboutAsync(member.UserId);
        var otherBefore = await HeldAboutAsync(other.UserId);

        before.Signals.Should().BeGreaterThan(0);
        before.Profiles.Should().Be(1);
        before.Settings.Should().Be(1);
        before.Feedback.Should().BeGreaterThan(0);
        before.Sets.Should().Be(2, "a page, and a refreshed page");
        before.Withdrawn.Should().Be(1, "a guide of theirs that was taken down before they left");
        (await HiddenSetsAsync(member.UserId)).Should().Be(1, "one of them hidden, as the retention sweep used to");

        var candidate = await CandidateAsync(member.OwnContent);
        var setRows = await SetRowsOfAsync(member.UserId);
        var tables = await SetTablesAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.UserId);

        preview.Outcome(SignalsDataSet).Should().Be((ErasureOutcome.Deleted, before.Signals));
        preview.Outcome(ProfileDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(SettingsDataSet).Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome(FeedbackDataSet).Should().Be((ErasureOutcome.Deleted, before.Feedback));
        preview.Outcome(SetsDataSet).Should().Be((ErasureOutcome.Deleted, 2), "the hidden page included");
        preview.Outcome(WithdrawnDataSet).Should().Be((ErasureOutcome.Deleted, 1));

        var erased = await Factory.EraseModuleAsync(Module, member.UserId);
        preview.ShouldMatchErasure(erased);

        (await HeldAboutAsync(member.UserId)).Should().Be(new Held(0, 0, 0, 0, 0, 0),
            "nothing is left, hidden pages included");

        // The pages went with every item and score breakdown they owned.
        (await SetTablesAsync()).Should().Be((tables.Items - setRows.Items, tables.Contributions - setRows.Contributions));

        // The candidate mirroring what the member still shows is the owning module's to retire.
        (await CandidateAsync(member.OwnContent)).Should().Be(candidate);

        (await HeldAboutAsync(other.UserId)).Should().Be(otherBefore);

        (await Factory.EraseModuleAsync(Module, member.UserId)).ShouldHoldNothing();

        (await Factory.PreviewAccountErasureAsync(member.UserId)).ModulesWithoutErasureProvider
            .Should().NotContain(Module);
    }

    /// <summary>
    /// An erasure takes the member's pages down by publishing that it did, and those events arrive after this
    /// module's part of it has run. The copy goes then. That of a member who is still here is kept a while.
    /// </summary>
    [Fact]
    public async Task What_the_erasure_takes_down_leaves_no_copy_behind()
    {
        var member = await SeedAsync();
        var other = await SeedAsync();

        await Factory.EraseModuleAsync(Module, member.UserId);
        await Factory.EraseAccountAsync(member.UserId);

        (await CandidateAsync(member.OwnContent)).IsActive.Should().BeTrue("nothing has taken it down yet");

        foreach (var author in new[] { member, other })
        {
            await Factory.PublishFactsAsync(new GuideDeletedIntegrationEvent
            {
                GuideId = author.OwnContent,
                AuthorId = author.UserId,
                DeletedAt = DateTimeOffset.UtcNow
            });
        }

        await Factory.DrainOutboxAsync();

        (await Factory.ReadAsync(db => db.Set<RecommendationCandidate>().IgnoreQueryFilters()
                .CountAsync(row => row.OwnerUserId == UserId.From(member.UserId))))
            .Should().Be(0, "no copy of anything they had published is left");

        (await CandidateAsync(other.OwnContent)).Should().Be((other.UserId, false, false),
            "the same event only takes down the copy of a member who is still here");
    }

    /// <summary>
    /// The sweep's own pass, driven: sets older than the retention window are deleted — a set an older
    /// sweep had only hidden included — and a newer one stays.
    /// </summary>
    [Fact]
    public async Task The_retention_sweep_removes_old_pages_rather_than_hiding_them()
    {
        var (_, auth) = await RegisterAndVerifyAsync();
        var owner = auth.User.Id;
        var now = DateTimeOffset.UtcNow;

        var old = await AddSetAsync(owner, now.AddDays(-40));
        var hidden = await AddSetAsync(owner, now.AddDays(-45));
        var fresh = await AddSetAsync(owner, now.AddDays(-1));

        await HideAsync(hidden);

        var tables = await SetTablesAsync();

        await Factory.Services.GetServices<IHostedService>()
            .OfType<RecommendationRetentionSweep>().Single()
            .RunOnceAsync();

        (await SetExistsAsync(old)).Should().BeFalse("a set past the window is deleted, not hidden");
        (await SetExistsAsync(hidden)).Should().BeFalse("and so is one an older sweep had only hidden");
        (await SetExistsAsync(fresh)).Should().BeTrue("a set inside the window stays");

        (await SetTablesAsync()).Should().Be((tables.Items - 2, tables.Contributions - 2),
            "each deleted page took its item and the item's score breakdown with it");
    }

    [Fact]
    public async Task Export_gives_back_the_settings_profile_signals_feedback_and_pages_as_the_member_saw_them()
    {
        var member = await SeedAsync();
        var held = await HeldAboutAsync(member.UserId);

        var sections = await Factory.ExportModuleAsync(Module, member.UserId);

        var settings = sections.Records(SettingsDataSet).Should().ContainSingle().Subject;
        settings["isPersonalizationEnabled"].Should().Be(true);
        settings["blockedTargets"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().ContainSingle().Which["targetId"].Should().Be(member.Blocked);

        var profile = sections.Records(ProfileDataSet).Should().ContainSingle().Subject;
        profile.Keys.Should().Contain(new[] { "completeness", "signalCount", "interests", "locations", "activity" });
        profile["interests"].Should().BeAssignableTo<IEnumerable<Dictionary<string, object?>>>()
            .Which.Should().Contain(interest => (string?)interest["key"] == "immigration");

        var signals = sections.Records(SignalsDataSet);
        signals.Should().HaveCount(held.Signals);
        signals.Should().OnlyContain(signal => signal.Keys.ToHashSet().SetEquals(
            new[] { "kind", "source", "targetType", "targetId", "key", "surface", "occurredAt" }),
            "the moment, and not the weight the platform gave it");

        sections.Records(FeedbackDataSet).Should().HaveCount(held.Feedback)
            .And.Contain(feedback => (string?)feedback["kind"] == "Dismissed");

        var pages = sections.Records(SetsDataSet);
        pages.Should().HaveCount(2);
        pages.SelectMany(page => (IEnumerable<Dictionary<string, object?>>)page["items"]!)
            .Should().NotBeEmpty()
            .And.OnlyContain(item => item.ContainsKey("score") && item.ContainsKey("reason") && item.ContainsKey("strategy"));

        sections.AllKeys().Should().NotContain(new[] { "weight", "userId", "ownerUserId" });

        (await Factory.ExportAccountAsync(member.UserId)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// An access-state change records an activity signal — for a member who is still here. For one who
    /// was erased, nothing: the store refuses them, and nothing rebuilds a profile from nothing.
    /// </summary>
    [Fact]
    public async Task Events_about_the_erased_member_record_no_signal()
    {
        var member = await SeedAsync();
        var other = await SeedAsync();

        await Factory.EraseModuleAsync(Module, member.UserId);
        await Factory.EraseAccountAsync(member.UserId);
        await Factory.DrainOutboxAsync();

        var otherBefore = await HeldAboutAsync(other.UserId);

        foreach (var userId in new[] { member.UserId, other.UserId })
        {
            await Factory.PublishFactsAsync(new UserAccessStateChangedIntegrationEvent
            {
                UserId = userId,
                FromState = "LimitedAccess",
                ToState = "Suspended",
                Reason = "PolicyViolation"
            });
        }

        await Factory.DrainOutboxAsync();

        (await HeldAboutAsync(other.UserId)).Signals.Should().BeGreaterThan(otherBefore.Signals,
            "the same event records a signal for a member who is still here");

        (await HeldAboutAsync(member.UserId)).Should().Be(new Held(0, 0, 0, 0, 0, 0));
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Seeded(Guid UserId, Guid OwnContent, Guid Blocked);

    /// <summary>
    /// A member with signals, a built profile, settings with a block, a dismissal, two pages of
    /// recommendations (the first hidden), a candidate that mirrors content of their own, and one that
    /// mirrors content they have taken down.
    /// </summary>
    private async Task<Seeded> SeedAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();
        var userId = auth.User.Id;

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        await Factory.DrainOutboxAsync();

        var ownContent = await ProjectCandidatesAsync(userId);

        // Two pages first, while the member is new: a member with no profile yet is served from the
        // cold-start pool, which is where the guides projected above are.
        var first = await ReadDataAsync<RecommendationPageShape>(await client.GetAsync($"{Root}/guides"));
        first.SetId.Should().NotBeNull("a page served from the engine is recorded as a set");

        var dismissed = first.Items.Should().NotBeEmpty().And.Subject.First();

        (await client.PostAsJsonAsync($"{Root}/dismiss", new
        {
            kind = "Dismissed",
            targetType = dismissed.TargetType,
            targetId = dismissed.TargetId,
            surface = "Guides",
            setId = first.SetId
        }, JsonOptions)).EnsureSuccessStatusCode();

        var second = await ReadDataAsync<RecommendationPageShape>(
            await client.GetAsync($"{Root}/guides?refresh=true"));
        second.SetId.Should().NotBeNull().And.NotBe(first.SetId!.Value);

        // The block is what writes the member's settings row: a member who never opened the settings
        // screen has none until they set something.
        var blocked = Guid.NewGuid();

        (await client.PostAsJsonAsync($"{Root}/preferences/blocks",
            new { targetType = "Guide", targetId = blocked }, JsonOptions)).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync($"{Root}/signals", new
        {
            signals = new[]
            {
                new { kind = "Viewed", key = "immigration", keyKind = "Category", countryCode = "MU" },
                new { kind = "Saved", key = "immigration", keyKind = "Category", countryCode = "MU" }
            }
        }, JsonOptions)).EnsureSuccessStatusCode();

        (await client.PostAsync($"{Root}/profile/refresh", null)).EnsureSuccessStatusCode();

        await HideAsync(RecommendationSetId.From(first.SetId!.Value));
        await Factory.DrainOutboxAsync();

        return new Seeded(userId, ownContent, blocked);
    }

    /// <summary>
    /// Guides for the member to be shown, one that mirrors content of the member's own — the shape a guide
    /// they published takes here — and one of theirs that was taken down.
    /// </summary>
    private async Task<Guid> ProjectCandidatesAsync(Guid owner)
    {
        using var scope = Factory.Services.CreateScope();

        var repository = scope.ServiceProvider.GetRequiredService<IRecommendationCandidateRepository>();
        var clock = scope.ServiceProvider.GetRequiredService<IClock>();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

        Guid own = Guid.NewGuid(), takenDown = Guid.NewGuid();

        foreach (var (targetId, index) in new[] { own, takenDown }.Concat(Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()))
                     .Select((id, index) => (id, index)))
        {
            var candidate = await repository.GetOrProjectAsync(
                RecommendationTargetType.Guide, targetId, "Guides", $"Guide {index}", CancellationToken.None);

            candidate.Describe(categoryKey: "immigration");
            candidate.Place("MU");
            candidate.Rate(0.5m + (index * 0.05m), 0.5m, 100 + index);
            candidate.Restrict(CandidateVisibility.Public);
            candidate.Schedule(clock.UtcNow.AddDays(-index - 1), clock.UtcNow.AddDays(-index - 1));
            candidate.SetAttributes([CandidateAttribute.Create(Guid.NewGuid(), InterestKind.Tag, "visa")]);

            if (targetId == own || targetId == takenDown)
            {
                candidate.Attribute(UserId.From(owner));
            }

            if (targetId == takenDown)
            {
                candidate.Withdraw();
            }

            repository.Update(candidate);
        }

        await unitOfWork.SaveChangesAsync(CancellationToken.None);

        return own;
    }

    /// <summary>Hides a set the way a remove always did: soft, through the ordinary save path.</summary>
    private async Task HideAsync(RecommendationSetId id)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        db.Remove(await db.Set<RecommendationSet>().SingleAsync(row => row.Id == id));
        await db.SaveChangesAsync();
    }

    private async Task<RecommendationSetId> AddSetAsync(Guid owner, DateTimeOffset generatedAt)
    {
        using var scope = Factory.Services.CreateScope();

        var set = RecommendationSet.Generate(
            RecommendationSetId.From(Guid.NewGuid()),
            UserId.From(owner),
            RecommendationSurface.Guides,
            [
                RecommendationItem.Create(
                    Guid.NewGuid(),
                    TargetReference.Create(RecommendationTargetType.Guide, Guid.NewGuid()),
                    0,
                    0.5m,
                    "popularity",
                    RecommendationExplanation.Create(
                        RecommendationReasonCode.MatchesInterests, "reason.interests", "Matches your interests",
                        RecommendationConfidence.Medium),
                    [StrategyContribution.Create(Guid.NewGuid(), "popularity", RankingStrategyKind.Popularity, 0.5m, 1m)])
            ],
            generatedAt,
            generatedAt.AddHours(1),
            isColdStart: false,
            candidateCount: 1,
            policyExclusionCount: 0,
            generationMilliseconds: 5);

        scope.ServiceProvider.GetRequiredService<IRecommendationSetRepository>().Add(set);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return set.Id;
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private sealed record Held(int Signals, int Profiles, int Settings, int Feedback, int Sets, int Withdrawn);

    /// <summary>What the module holds about one member, hidden pages included.</summary>
    private Task<Held> HeldAboutAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var id = UserId.From(userId);

            return new Held(
                await db.Set<UserSignal>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<PersonalizationProfile>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<PersonalizationPreference>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<RecommendationFeedback>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<RecommendationSet>().IgnoreQueryFilters().CountAsync(row => row.UserId == id),
                await db.Set<RecommendationCandidate>().IgnoreQueryFilters()
                    .CountAsync(row => row.OwnerUserId == id && !row.IsActive));
        });

    private Task<int> HiddenSetsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<RecommendationSet>().IgnoreQueryFilters()
            .CountAsync(row => row.UserId == UserId.From(userId) && row.IsDeleted));

    private Task<bool> SetExistsAsync(RecommendationSetId id) =>
        Factory.ReadAsync(db => db.Set<RecommendationSet>().IgnoreQueryFilters().AnyAsync(row => row.Id == id));

    /// <summary>The candidate's owner and state, which the erasure must leave as they were.</summary>
    private Task<(Guid? Owner, bool IsActive, bool IsDeleted)> CandidateAsync(Guid targetId) =>
        Factory.ReadAsync(async db =>
        {
            var candidate = await db.Set<RecommendationCandidate>().IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(row => row.Target.TargetId == targetId);

            return (candidate.OwnerUserId?.Value, candidate.IsActive, candidate.IsDeleted);
        });

    private Task<(int Items, int Contributions)> SetRowsOfAsync(Guid userId) =>
        Factory.ReadAsync(async db =>
        {
            var sets = await db.Set<RecommendationSet>().IgnoreQueryFilters().AsNoTracking()
                .Where(row => row.UserId == UserId.From(userId))
                .ToListAsync();

            return (sets.Sum(set => set.Items.Count),
                sets.Sum(set => set.Items.Sum(item => item.Contributions.Count)));
        });

    private async Task<(int Items, int Contributions)> SetTablesAsync() =>
        (await Factory.OwnedRowsAsync<RecommendationItem>(), await Factory.OwnedRowsAsync<StrategyContribution>());

    private static async Task<T> ReadDataAsync<T>(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();

        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Deserialize<T>(JsonOptions)!;
    }
}
