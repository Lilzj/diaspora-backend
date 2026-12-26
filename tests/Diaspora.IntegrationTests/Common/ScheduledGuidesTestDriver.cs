using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Infrastructure.Hosting;
using Diaspora.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Diaspora.IntegrationTests.Common;

/// <summary>Guides that were given a time, and the pass that publishes the ones whose time has come.</summary>
public static class ScheduledGuidesTestDriver
{
    /// <summary>A draft that is written, and whose time came <paramref name="minutesAgo"/>.</summary>
    public static async Task<GuideId> DueGuideAsync(
        this CustomWebApplicationFactory factory, ListingPerson author, string title, int minutesAgo)
    {
        var id = GuideId.From(await author.DraftGuideAsync(title));
        var due = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo);

        await author.SendAsync(
            $"/api/v1/guides/{id.Value}/schedule", new { publishAt = DateTimeOffset.UtcNow.AddDays(1) });
        await factory.OnTheDatabaseAsync(context => context.Set<Guide>()
            .Where(guide => guide.Id == id)
            .ExecuteUpdateAsync(change => change.SetProperty(guide => guide.ScheduledPublishAt, due)));

        return id;
    }

    public static Task PublishDueGuidesAsync(this CustomWebApplicationFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<GuideScheduledPublisher>().Single().RunOnceAsync();

    public static Task<GuideStatus> GuideStatusAsync(this CustomWebApplicationFactory factory, GuideId id) =>
        factory.OnTheDatabaseAsync(context => context.Set<Guide>()
            .Where(guide => guide.Id == id)
            .Select(guide => guide.Status)
            .SingleAsync());

    public static async Task<T> OnTheDatabaseAsync<T>(
        this CustomWebApplicationFactory factory, Func<DiasporaDbContext, Task<T>> asks)
    {
        using var scope = factory.Services.CreateScope();

        return await asks(scope.ServiceProvider.GetRequiredService<DiasporaDbContext>());
    }
}
