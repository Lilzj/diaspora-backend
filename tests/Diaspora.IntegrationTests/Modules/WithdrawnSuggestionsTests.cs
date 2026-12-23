using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Knowledge.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.ValueObjects;
using Diaspora.Modules.Recommendations.Infrastructure.Hosting;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What becomes of a suggestion once the page it suggested has been taken down — 23 Dec 2026.
/// <para>
/// Recommendations keeps its own copy of the title and summary of everything it suggests. When the page comes
/// down the copy is kept for sixty days, in case the page comes back, and is then deleted. The sweep that does
/// it had only ever hidden the row: the words stayed for good, and the page could never be suggested again,
/// because the index on it counts hidden rows and the upsert cannot see them.
/// </para>
/// </summary>
[Collection(DiscoveryCollection.Name)]
public sealed class WithdrawnSuggestionsTests : PooledIdentityTestBase
{
    public WithdrawnSuggestionsTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Sixty_days_after_a_page_came_down_its_copy_is_deleted()
    {
        var author = await MemberAsync();

        Guid old = Guid.NewGuid(), hidden = Guid.NewGuid(), recent = Guid.NewGuid(), live = Guid.NewGuid();

        await PublishAsync(author, old, hidden, recent, live);
        await ArchiveAsync(old, hidden, recent);

        await LastTouchedAsync(61, old, hidden, live);
        await LastTouchedAsync(59, recent);
        await HideAsync(hidden);

        var tags = await Factory.OwnedRowsAsync<CandidateAttribute>();

        await SweepAsync();

        (await CopiesAsync(old, hidden, recent, live)).Select(copy => copy.Target.TargetId)
            .Should().BeEquivalentTo([recent, live],
                "one taken down long ago goes, one an earlier sweep had only hidden goes with it, and one that " +
                "may still come back stays, as does one that never came down");

        (await Factory.OwnedRowsAsync<CandidateAttribute>()).Should().Be(tags - 2, "each took its tag with it");
    }

    [Fact]
    public async Task A_page_published_again_after_that_is_suggested_again()
    {
        var author = await MemberAsync();
        var guide = Guid.NewGuid();

        await PublishAsync(author, guide);
        await ArchiveAsync(guide);
        await LastTouchedAsync(61, guide);
        await SweepAsync();

        await PublishAsync(author, guide);

        var copy = (await CopiesAsync(guide)).Should().ContainSingle().Subject;

        copy.IsActive.Should().BeTrue();
        copy.IsDeleted.Should().BeFalse();
        copy.Title.Should().Be("Moving to Leeds");
    }

    [Fact]
    public async Task News_about_a_page_that_has_no_copy_does_not_make_an_empty_one()
    {
        var now = DateTimeOffset.UtcNow;
        Guid read = Guid.NewGuid(), unfeatured = Guid.NewGuid();

        await Factory.PublishFactsAsync(
            new GuideViewMilestoneReachedIntegrationEvent { GuideId = read, TotalViews = 1_000, MilestoneAt = now },
            new KnowledgeGuideUnfeaturedIntegrationEvent
            {
                GuideId = unfeatured,
                CountryCode = "GB",
                ChangedBy = Guid.NewGuid(),
                ChangedAt = now
            });

        await Factory.DrainOutboxAsync();

        (await CopiesAsync(read, unfeatured)).Should().BeEmpty("a card with no title is one anybody could be shown");
    }

    private async Task<Guid> MemberAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        return auth.User.Id;
    }

    private async Task PublishAsync(Guid author, params Guid[] guides)
    {
        await Factory.PublishFactsAsync([.. guides.Select(guide => new GuidePublishedIntegrationEvent
        {
            GuideId = guide,
            Slug = $"moving-to-leeds-{guide:N}",
            Title = "Moving to Leeds",
            Summary = "What it costs, and who to ask.",
            CategoryKey = "relocation",
            Tags = ["housing"],
            CountryCode = "GB",
            Language = "en",
            AuthorId = author,
            Version = 1,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        })]);

        await Factory.DrainOutboxAsync();
    }

    private async Task ArchiveAsync(params Guid[] guides)
    {
        await Factory.PublishFactsAsync([.. guides.Select(guide => new GuideArchivedIntegrationEvent
        {
            GuideId = guide,
            ArchivedAt = DateTimeOffset.UtcNow
        })]);

        await Factory.DrainOutboxAsync();

        (await CopiesAsync(guides)).Should().HaveCount(guides.Length)
            .And.OnlyContain(copy => !copy.IsActive, "taken down, and kept for now");
    }

    private async Task LastTouchedAsync(int daysAgo, params Guid[] guides)
    {
        var then = DateTimeOffset.UtcNow.AddDays(-daysAgo);

        (await Factory.ReadAsync(db => db.Set<RecommendationCandidate>().IgnoreQueryFilters()
                .Where(copy => guides.Contains(copy.Target.TargetId))
                .ExecuteUpdateAsync(row => row.SetProperty(copy => copy.ModifiedAt, then))))
            .Should().Be(guides.Length);
    }

    /// <summary>Hides a copy the way the sweep always did: a remove, through the ordinary save.</summary>
    private async Task HideAsync(Guid guide)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        db.Remove(await db.Set<RecommendationCandidate>().SingleAsync(copy => copy.Target.TargetId == guide));
        await db.SaveChangesAsync();

        (await CopiesAsync(guide)).Should().ContainSingle(copy => copy.IsDeleted, "hidden, with every word in it");
    }

    private Task<int> SweepAsync() =>
        Factory.Services.GetServices<IHostedService>().OfType<CandidatePruningSweep>().Single().RunOnceAsync();

    /// <summary>The copies held of these pages, hidden ones included.</summary>
    private Task<List<RecommendationCandidate>> CopiesAsync(params Guid[] guides) =>
        Factory.ReadAsync(db => db.Set<RecommendationCandidate>().IgnoreQueryFilters().AsNoTracking()
            .Where(copy => guides.Contains(copy.Target.TargetId))
            .ToListAsync());
}
