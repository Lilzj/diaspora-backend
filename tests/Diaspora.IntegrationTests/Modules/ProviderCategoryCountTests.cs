using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Providers.Infrastructure.Hosting;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The number beside each service category, which was 0 for its whole life.
/// <para>
/// <b>The sweep that counts was the only thing that ever wrote it, and it counted onto copies.</b> It
/// listed the categories with <c>AsNoTracking</c>, set each one's count and saved, and there was
/// nothing to save. No error, no log line, and a zero that looks like a quiet category. The rule that
/// refuses this (DSP3004) found it on its first run, 22 Dec 2026.
/// </para>
/// <para>
/// Counts are compared with what they were, because the collection shares one database and the
/// neighbours register businesses too.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class ProviderCategoryCountTests : PooledIdentityTestBase
{
    private const string Root = "/api/v1/providers";

    public ProviderCategoryCountTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_sweep_saves_how_many_businesses_each_category_holds()
    {
        // The first pass counts what the neighbours left, so the second can only find this business.
        await SweepAsync();
        await OpenBusinessAsync("Count Me In Kitchen");
        var before = await CountsAsync();

        await SweepAsync();
        var after = await CountsAsync();

        after["restaurants"].Should().Be(before["restaurants"] + 1);
        after["food-restaurants"].Should().Be(
            before["food-restaurants"] + 1, "a category counts everything beneath it");
        after["finance-legal"].Should().Be(before["finance-legal"], "nobody opened one of those");
    }

    /// <summary>One pass, run by hand. The factory keeps the timer off.</summary>
    private Task SweepAsync() =>
        Factory.Services.GetServices<IHostedService>().OfType<ProviderSweeper>().Single().SweepAsync();

    /// <summary>What the discovery tab reads: a request of its own, so only a saved count shows.</summary>
    private async Task<Dictionary<string, int>> CountsAsync() =>
        (await IdentityApiClient.ReadDataAsync<List<CategoryShape>>(
            await HttpClient.GetAsync($"{Root}/categories")))
        .ToDictionary(category => category.Slug, category => category.ProviderCount);

    /// <summary>A business its owner has published. Leaves the owner signed in.</summary>
    private async Task OpenBusinessAsync(string name)
    {
        var (_, owner) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(owner.Tokens.AccessToken);

        var registered = await HttpClient.PostAsJsonAsync(Root, new
        {
            name,
            providerType = "Business",
            category = "Restaurants",
            cityName = "London",
            countryCode = "GB",
            phone = "+447700900456"
        });

        registered.IsSuccessStatusCode.Should().BeTrue(await registered.Content.ReadAsStringAsync());

        var provider = await IdentityApiClient.ReadDataAsync<ProviderShape>(registered);
        var published = await HttpClient.PutAsJsonAsync(
            $"{Root}/{provider.ProviderId}/status", new { status = "Active" });

        published.IsSuccessStatusCode.Should().BeTrue(await published.Content.ReadAsStringAsync());
    }

    // ── Wire shapes, re-declared by hand ────────────────────────────────────────────────────

    private sealed record CategoryShape
    {
        public string Slug { get; init; } = string.Empty;

        public int ProviderCount { get; init; }
    }

    private sealed record ProviderShape
    {
        public Guid ProviderId { get; init; }
    }
}
