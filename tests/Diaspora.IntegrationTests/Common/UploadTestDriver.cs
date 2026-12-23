using System.Net;
using System.Net.Http.Headers;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// A member's upload, the days that pass over it and Media's sweep: what a suite needs to ask whether a file that
/// was saved is still there later.
/// <para>
/// Through the upload route and the real sweep, over the real storage. A file is lost between two parts that are each
/// correct, so a test that stands in for either of them cannot see it.
/// </para>
/// </summary>
internal static class UploadTestDriver
{
    /// <summary>An hour past the time an upload nothing claimed is kept for.</summary>
    public static readonly TimeSpan PastTheGrace = TimeSpan.FromHours(49);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>One upload, as the app sends a photograph.</summary>
    public static async Task<Guid> UploadAsync(this HttpClient client, string kind = "image")
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent(kind), "kind");

        var uploaded = await client.PostAsync("/api/v1/media/uploads/direct", form);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());

        return (await IdentityApiClient.ReadDataAsync<Uploaded>(uploaded)).MediaId;
    }

    /// <summary>The photograph of a document or a face, in the kind the app's identity screens upload it as.</summary>
    public static Task<Guid> UploadIdentityPhotoAsync(this HttpClient client) =>
        client.UploadAsync("verificationDocument");

    /// <summary>Lets time pass over some uploads, and runs the sweep once.</summary>
    public static async Task SweepAfterAsync(
        this CustomWebApplicationFactory factory, TimeSpan time, params Guid[] mediaIds)
    {
        await factory.AgeUploadsAsync(time, mediaIds);
        await factory.SweepUploadsAsync();
    }

    /// <summary>
    /// Moves uploads back in time. Straight to the rows, because the save that audits a change keeps the date a row
    /// was made.
    /// </summary>
    public static async Task AgeUploadsAsync(
        this CustomWebApplicationFactory factory, TimeSpan time, params Guid[] mediaIds)
    {
        using var scope = factory.Services.CreateScope();

        var ids = mediaIds.Select(MediaId.From).ToList();
        var when = DateTimeOffset.UtcNow - time;

        var moved = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<MediaAsset>()
            .IgnoreQueryFilters()
            .Where(asset => ids.Contains(asset.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(asset => asset.CreatedAt, when));

        moved.Should().Be(ids.Count, "every upload the test names exists");
    }

    /// <summary>One pass of the sweep. The host leaves it to the tests.</summary>
    public static Task SweepUploadsAsync(this CustomWebApplicationFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<MediaSweeper>().Single().SweepAsync();

    /// <summary>Whether an upload can still be read: its row is not deleted, and its file is in storage.</summary>
    public static async Task<bool> IsKeptAsync(this CustomWebApplicationFactory factory, Guid mediaId)
    {
        var asset = await factory.UploadedAsync(mediaId);

        if (asset is null)
        {
            return false;
        }

        var storage = factory.Services.GetRequiredService<StorageProviderRegistry>().Resolve(asset.Location.Provider);
        storage.IsSuccess.Should().BeTrue();

        var stored = await storage.Value.ExistsAsync(asset.Location.Container, asset.Location.Key);
        stored.Should().Be(!asset.IsDeleted, "a file and what is recorded about it go together");

        return stored;
    }

    /// <summary>What Media records about an upload, a deleted one included.</summary>
    public static async Task<MediaAsset?> UploadedAsync(this CustomWebApplicationFactory factory, Guid mediaId)
    {
        using var scope = factory.Services.CreateScope();
        var id = MediaId.From(mediaId);

        return await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<MediaAsset>()
            .IgnoreQueryFilters()
            .AsNoTracking()
            .SingleOrDefaultAsync(asset => asset.Id == id);
    }

    private sealed record Uploaded(Guid MediaId);
}
