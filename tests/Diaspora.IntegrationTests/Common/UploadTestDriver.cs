using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Recovery;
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

    /// <summary>Where a photo for an appeal is uploaded, which is the only place a suspended member may upload to.</summary>
    public const string ForAppeal = "/api/v1/media/uploads/appeal";

    /// <summary>One upload, as the app sends a photograph.</summary>
    public static async Task<Guid> UploadAsync(this HttpClient client, string kind = "image") =>
        await IdOfAsync(await client.SendPhotoAsync("/api/v1/media/uploads/direct", ("kind", kind)));

    /// <summary>A photograph for an appeal.</summary>
    public static async Task<Guid> UploadForAppealAsync(this HttpClient client) =>
        await IdOfAsync(await client.SendPhotoAsync(ForAppeal));

    /// <summary>A photograph in a form, with the other fields a test wants in it, and the answer.</summary>
    public static Task<HttpResponseMessage> SendPhotoAsync(
        this HttpClient client, string route, params (string Name, string Value)[] fields) =>
        client.SendFileAsync(route, OnePixelPng, fields);

    /// <summary>The same with any bytes, under the name of a photograph.</summary>
    public static async Task<HttpResponseMessage> SendFileAsync(
        this HttpClient client, string route, byte[] bytes, params (string Name, string Value)[] fields)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(bytes);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");

        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        return await client.PostAsync(route, form);
    }

    private static async Task<Guid> IdOfAsync(HttpResponseMessage uploaded)
    {
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());

        return (await IdentityApiClient.ReadDataAsync<Uploaded>(uploaded)).MediaId;
    }

    /// <summary>The photograph of a document or a face, in the kind the app's identity screens upload it as.</summary>
    public static Task<Guid> UploadIdentityPhotoAsync(this HttpClient client) =>
        client.UploadAsync("verificationDocument");

    /// <summary>The same photograph, named the way a member's own check names it.</summary>
    public static async Task<string> UploadDocumentAsync(this HttpClient client) =>
        MediaFileReference.To(await client.UploadIdentityPhotoAsync());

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
    public static Task AgeUploadsAsync(
        this CustomWebApplicationFactory factory, TimeSpan time, params Guid[] mediaIds) =>
        factory.WriteAsync(asset => asset.CreatedAt, DateTimeOffset.UtcNow - time, mediaIds);

    /// <summary>Makes some uploads another member's. A row that names them names somebody else's file from then on.</summary>
    public static Task GiveUploadsToAsync(
        this CustomWebApplicationFactory factory, Guid member, params Guid[] mediaIds) =>
        factory.WriteAsync(asset => asset.UploadedBy, UserId.From(member), mediaIds);

    /// <summary>
    /// Takes the claims off some uploads, which is how a file was stored before the module whose row names it learned to
    /// claim it.
    /// </summary>
    public static async Task ForgetClaimsAsync(this CustomWebApplicationFactory factory, params Guid[] mediaIds)
    {
        using var scope = factory.Services.CreateScope();

        var ids = mediaIds.Select(MediaId.From).ToList();
        var assets = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<MediaAsset>()
            .Where(asset => ids.Contains(asset.Id))
            .ToListAsync();

        assets.Should().HaveCount(ids.Count, "every upload the test names exists");
        assets.ForEach(asset => asset.Release());

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>One pass of the sweep. The host leaves it to the tests.</summary>
    public static Task SweepUploadsAsync(this CustomWebApplicationFactory factory) =>
        factory.Services.GetServices<IHostedService>().OfType<MediaSweeper>().Single().SweepAsync();

    /// <summary>
    /// One pass of the retention worker over what members sent to be checked, with the period the platform sets for it.
    /// The host leaves this to the tests as well.
    /// </summary>
    public static async Task LetGoOfReviewFilesAsync(this CustomWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();

        var sweeper = scope.ServiceProvider.GetServices<IRetentionSweeper>()
            .Should().ContainSingle(candidate => candidate.DataSet == "files sent for review").Subject;
        var period = scope.ServiceProvider.GetRequiredService<IOperationalPolicyCatalog>()
            .Find<RecoveryPolicy>(sweeper.PolicyName)?.RetentionPeriod;

        period.Should().NotBeNull("without a period the worker never runs the sweep");

        await sweeper.SweepAsync(DateTimeOffset.UtcNow - period!.Value, batchSize: 500);
    }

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

    /// <summary>Those of some uploads that can still be read, in the order they are named.</summary>
    public static async Task<IReadOnlyList<Guid>> KeptAsync(
        this CustomWebApplicationFactory factory, params Guid[] mediaIds)
    {
        var kept = new List<Guid>();

        foreach (var mediaId in mediaIds)
        {
            if (await factory.IsKeptAsync(mediaId))
            {
                kept.Add(mediaId);
            }
        }

        return kept;
    }

    /// <summary>What an upload is held for: the kind of thing, and which one. Null when nothing holds it.</summary>
    public static async Task<(MediaOwnerType Kind, Guid Id)?> HolderAsync(
        this CustomWebApplicationFactory factory, Guid mediaId)
    {
        var owner = (await factory.UploadedAsync(mediaId))?.Owner;

        return owner is { IsAssigned: true } ? (owner.Type, owner.Id) : null;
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

    private static async Task WriteAsync<TValue>(
        this CustomWebApplicationFactory factory,
        Expression<Func<MediaAsset, TValue>> field,
        TValue value,
        IReadOnlyCollection<Guid> mediaIds)
    {
        using var scope = factory.Services.CreateScope();

        var ids = mediaIds.Select(MediaId.From).ToList();

        var written = await scope.ServiceProvider.GetRequiredService<DiasporaDbContext>()
            .Set<MediaAsset>()
            .IgnoreQueryFilters()
            .Where(asset => ids.Contains(asset.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(field, value));

        written.Should().Be(ids.Count, "every upload the test names exists");
    }

    private sealed record Uploaded(Guid MediaId);
}

/// <summary>What the app is told when something it sent was not taken.</summary>
internal sealed record Refusal(HttpStatusCode Status, string? Code, string? Words)
{
    /// <summary>A file that is not the member's own upload, or is gone, on anything but a check or an appeal.</summary>
    public static readonly Refusal FileNotFound = new(
        HttpStatusCode.BadRequest,
        "media.named-file.not-found",
        "We could not find one of the files you added. Please add it again.");

    /// <summary>The same on a check or an appeal: one answer, whether it is somebody else's, or gone, or never was.</summary>
    public static readonly Refusal ReviewFileNotFound = FileNotFound with { Code = "trust.document.not-found" };

    public static async Task<Refusal> ReadAsync(HttpResponseMessage response)
    {
        response.IsSuccessStatusCode.Should().BeFalse(await response.Content.ReadAsStringAsync());

        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();

        return new Refusal(
            response.StatusCode, problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString());
    }
}
