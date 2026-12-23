using Diaspora.Contracts.Media.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Hosting;
using Diaspora.Modules.Media.Options;
using Diaspora.Modules.Media.Persistence.Repositories;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// The last look before an upload nothing has claimed is deleted, 23 Dec 2026: every module is asked what its rows name.
/// What each module answers is tested over HTTP; this is what the sweep does with it.
/// </summary>
public sealed class MediaSweeperTests : IDisposable
{
    private static readonly UserId Member = UserId.New();

    private readonly MediaErasureTestHost _host = new();

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task What_a_row_names_is_claimed_for_it_and_the_rest_is_deleted()
    {
        var named = Stored();
        var forgotten = Stored();
        var page = Guid.NewGuid();
        _host.Clock.Advance(TimeSpan.FromHours(49));

        await SweepAsync(new Module(), new Module(new FileInUse(
            named.Id.Value, MediaOwnerType.SellerProfile, page, MediaReferenceRoles.Logo, [Guid.NewGuid(), Member.Value])));

        _host.Storage.DeletedPrefixes.Should().Equal(forgotten.Location.Key.Prefix);
        Left().Should().ContainSingle().Which.Should().BeEquivalentTo(new
        {
            named.Id,
            Role = MediaReferenceRoles.Logo,
            Owner = new { Type = MediaOwnerType.SellerProfile, Id = page }
        });
    }

    [Fact]
    public async Task A_file_is_not_claimed_for_a_row_that_is_not_its_uploaders()
    {
        var upload = Stored();
        _host.Clock.Advance(TimeSpan.FromHours(49));

        await SweepAsync(new Module(new FileInUse(
            upload.Id.Value, MediaOwnerType.SellerProfile, Guid.NewGuid(), MediaReferenceRoles.Logo, [Guid.NewGuid()])));

        Left().Should().BeEmpty();
    }

    /// <summary>
    /// A module that cannot answer may be the one that needs the file. The uploads wait for a pass that hears from all.
    /// </summary>
    [Fact]
    public async Task Nothing_unclaimed_is_deleted_while_a_module_cannot_say_what_it_names()
    {
        var upload = Stored();
        _host.Clock.Advance(TimeSpan.FromHours(49));

        await SweepAsync(new Module(), new Unreachable());

        _host.Storage.DeletedPrefixes.Should().BeEmpty();
        Left().Should().ContainSingle();

        await SweepAsync(new Module());

        _host.Storage.DeletedPrefixes.Should().Equal(upload.Location.Key.Prefix);
        Left().Should().BeEmpty();
    }

    private MediaAsset Stored()
    {
        var asset = _host.Asset(uploader: Member);
        _host.Seed(asset);

        return asset;
    }

    private List<MediaAsset> Left()
    {
        using var context = _host.NewContext();

        return [.. context.Set<MediaAsset>()];
    }

    /// <summary>One pass of the real sweep, over the real repositories, with these modules to ask.</summary>
    private async Task SweepAsync(params IFilesInUse[] modules)
    {
        var services = new ServiceCollection();

        services.AddScoped(_ => _host.NewContext());
        services.AddScoped<IUnitOfWork>(scope => scope.GetRequiredService<DiasporaDbContext>());
        services.AddScoped<IMediaAssetRepository, MediaAssetRepository>();
        services.AddScoped<IUploadSessionRepository, UploadSessionRepository>();
        services.AddScoped(scope => _host.Eraser(scope.GetRequiredService<DiasporaDbContext>()));
        services.AddSingleton<IClock>(_host.Clock);
        services.AddSingleton(new StorageProviderRegistry(
            [_host.Storage],
            Options.Create(new MediaStorageOptions { DefaultProvider = RecordingStorageProvider.ProviderName })));

        foreach (var module in modules)
        {
            services.AddSingleton(module);
        }

        await using var provider = services.BuildServiceProvider();
        using var sweeper = new MediaSweeper(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new MediaUploadOptions()),
            NullLogger<MediaSweeper>.Instance);

        await sweeper.SweepAsync();
    }

    private sealed class Module(params FileInUse[] files) : IFilesInUse
    {
        public Task<IReadOnlyList<FileInUse>> FindAsync(
            IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileInUse>>([.. files.Where(file => mediaIds.Contains(file.MediaId))]);
    }

    private sealed class Unreachable : IFilesInUse
    {
        public Task<IReadOnlyList<FileInUse>> FindAsync(
            IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default) =>
            throw new TimeoutException("The module's table did not answer.");
    }
}
