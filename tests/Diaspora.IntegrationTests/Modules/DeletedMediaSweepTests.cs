using System.Net;
using System.Net.Http.Headers;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Hosting;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The sweeper's pass over what members deleted — 21 Dec 2026.
/// <para>
/// A member's delete is soft, and the bytes were to "go on the sweeper's schedule". The sweeper's own
/// summary promised three populations and its pass ran two: every upload a member deleted kept its file in
/// storage and its row, with the file name and caption, for good. Over the real host and the real storage
/// provider: past the grace the file and the row go; inside it, neither does; and a second pass finds
/// nothing more to do.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class DeletedMediaSweepTests : PooledIdentityTestBase
{
    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public DeletedMediaSweepTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_sweeper_removes_a_deleted_uploads_file_and_row_after_the_grace_and_not_before()
    {
        var (_, member) = await RegisterAndVerifyAsync();
        Api.Authenticate(member.Tokens.AccessToken);

        var pastGrace = await UploadAndDeleteAsync();
        var withinGrace = await UploadAndDeleteAsync();

        // Forty-nine hours ago: an hour past the deleted-asset grace.
        await DeletedAtAsync(pastGrace, DateTimeOffset.UtcNow.AddHours(-49));

        var pastGraceLocation = (await RowAsync(pastGrace))!.Location;
        var withinGraceLocation = (await RowAsync(withinGrace))!.Location;

        (await StoredAsync(pastGraceLocation)).Should().BeTrue("the delete left the file in storage, as it always has");

        await Sweeper().SweepAsync();

        (await RowAsync(pastGrace)).Should().BeNull("past its grace the deleted upload's row goes");
        (await StoredAsync(pastGraceLocation)).Should().BeFalse("and its file before it");

        (await RowAsync(withinGrace))!.IsDeleted.Should().BeTrue("inside its grace a deleted upload is left as it was");
        (await StoredAsync(withinGraceLocation)).Should().BeTrue();

        await Sweeper().SweepAsync();

        (await RowAsync(withinGrace)).Should().NotBeNull("a second pass finds nothing more that is due");
        (await StoredAsync(withinGraceLocation)).Should().BeTrue();
    }

    private MediaSweeper Sweeper() =>
        Factory.Services.GetServices<IHostedService>().OfType<MediaSweeper>().Single();

    /// <summary>One direct upload of a one-pixel image, then the member's own delete of it.</summary>
    private async Task<Guid> UploadAndDeleteAsync()
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        var uploaded = await HttpClient.PostAsync("/api/v1/media/uploads/direct", form);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());

        var mediaId = (await IdentityApiClient.ReadDataAsync<UploadedShape>(uploaded)).MediaId;

        var deleted = await HttpClient.DeleteAsync($"/api/v1/media/{mediaId}");
        deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync());

        return mediaId;
    }

    private async Task DeletedAtAsync(Guid mediaId, DateTimeOffset when)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = MediaId.From(mediaId);

        var asset = await context.Set<MediaAsset>().IgnoreQueryFilters().SingleAsync(row => row.Id == id);
        asset.IsDeleted.Should().BeTrue("only a deleted upload has a deletion to move");
        context.Entry(asset).Property(nameof(MediaAsset.DeletedAt)).CurrentValue = when;

        await context.SaveChangesAsync();
    }

    private async Task<MediaAsset?> RowAsync(Guid mediaId)
    {
        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var id = MediaId.From(mediaId);

        return await context.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(row => row.Id == id);
    }

    private async Task<bool> StoredAsync(StorageLocation location)
    {
        var provider = Factory.Services.GetRequiredService<StorageProviderRegistry>().Resolve(location.Provider);
        provider.IsSuccess.Should().BeTrue();

        return await provider.Value.ExistsAsync(location.Container, location.Key);
    }

    private sealed record UploadedShape(Guid MediaId);
}
