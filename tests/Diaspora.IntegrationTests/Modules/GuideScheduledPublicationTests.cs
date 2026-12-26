using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Versions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>Guides that were given a time go out by themselves, each on its own (26 Dec 2026).</summary>
[Collection(AssortedCollection.Name)]
public sealed class GuideScheduledPublicationTests : PooledIdentityTestBase
{
    public GuideScheduledPublicationTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// The database refuses the first one, because a version with the number it is about to get is there already. That
    /// one waits for the next pass, and whoever is behind it does not.
    /// </summary>
    [Fact]
    public async Task A_guide_that_cannot_be_saved_does_not_hold_up_the_next_one()
    {
        var author = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var refused = await Factory.DueGuideAsync(author, "Opening a bank account", minutesAgo: 10);
        var next = await Factory.DueGuideAsync(author, "Registering with a doctor", minutesAgo: 5);

        await AddFirstVersionAsync(refused);
        await Factory.PublishDueGuidesAsync();

        (Refused: await Factory.GuideStatusAsync(refused), Next: await Factory.GuideStatusAsync(next))
            .Should().Be((GuideStatus.Draft, GuideStatus.Published));
    }

    private Task<int> AddFirstVersionAsync(GuideId id) => Factory.OnTheDatabaseAsync(async context =>
    {
        var guide = await context.Set<Guide>().AsNoTracking().SingleAsync(guide => guide.Id == id);

        context.Add(GuideVersion.Create(
            GuideVersionId.From(Guid.NewGuid()), guide.Id, 1, guide.Title, null, guide.Language, guide.CategoryKey,
            "{}", null, guide.AuthorId, DateTimeOffset.UtcNow, 1, 1).Value);

        return await context.SaveChangesAsync();
    });
}
