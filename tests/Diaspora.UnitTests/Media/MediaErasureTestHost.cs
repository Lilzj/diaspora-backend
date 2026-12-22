using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Options;
using Diaspora.Modules.Media.Persistence;
using Diaspora.Modules.Media.Persistence.Repositories;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Persistence.Modules;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Media's real model in a real <see cref="DiasporaDbContext"/> over an isolated in-memory SQLite database,
/// with a storage provider that records what it is asked to delete (21 Dec 2026).
/// <para>
/// The real repositories and the real purge, so erasing an asset goes through the same save path and the
/// same soft-delete conversion it does on the platform; only the object store is a stand-in, because what
/// it is asked, and when, is what the tests look at. Its own model cache key, for the reason
/// <c>AtomicTestModelCacheKeyFactory</c> gives.
/// </para>
/// </summary>
public sealed class MediaErasureTestHost : IDisposable
{
    /// <summary>A one-pixel PNG: real bytes, so a hash and a size can be taken of them.</summary>
    public static readonly byte[] Pixel = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly IReadOnlyList<IDatabaseContributor> Contributors = [new MediaDatabaseContributor()];

    private readonly SqliteConnection _connection;
    private readonly DbContextOptions<DiasporaDbContext> _options;

    public MediaErasureTestHost()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();

        _options = new DbContextOptionsBuilder<DiasporaDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IModelCacheKeyFactory, MediaErasureTestModelCacheKeyFactory>()
            .Options;

        using var context = NewContext();
        context.Database.EnsureCreated();
    }

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));

    internal RecordingStorageProvider Storage { get; } = new();

    public DiasporaDbContext NewContext() =>
        new(_options, FakeCurrentUser.Anonymous(), Clock, eventDispatcher: null, Contributors);

    /// <summary>The eraser as the module composes it, on one context.</summary>
    public MediaEraser Eraser(DiasporaDbContext context) =>
        new(
            new MediaAssetRepository(context),
            new MediaCollectionRepository(context),
            new ProcessingJobRepository(context),
            new UploadSessionRepository(context),
            new StorageProviderRegistry(
                [Storage],
                Options.Create(new MediaStorageOptions { DefaultProvider = RecordingStorageProvider.ProviderName })),
            new ErasurePurge(context),
            NullLogger<MediaEraser>.Instance);

    /// <summary>
    /// Saves each entity in a unit of work of its own. An owned value an aggregate holds — an unclaimed
    /// asset's <see cref="MediaOwner.Unassigned"/>, which is one shared instance — cannot be tracked under
    /// two owners at once, and on the platform no single unit of work ever creates two such assets either.
    /// </summary>
    public void Seed(params object[] entities)
    {
        ArgumentNullException.ThrowIfNull(entities);

        foreach (var entity in entities)
        {
            using var context = NewContext();

            context.Add(entity);
            context.SaveChanges();
        }
    }

    /// <summary>Every asset row, deleted ones included.</summary>
    public int AssetRows()
    {
        using var context = NewContext();

        return context.Set<MediaAsset>().IgnoreQueryFilters().Count();
    }

    /// <summary>
    /// An image stored with <paramref name="provider"/>, claimed by <paramref name="owner"/> when given, and
    /// uploaded by <paramref name="uploader"/> or by nobody in particular.
    /// </summary>
    public MediaAsset Asset(
        MediaOwner? owner = null,
        string provider = RecordingStorageProvider.ProviderName,
        UserId? uploader = null,
        string fileName = "pixel.png",
        MediaKind kind = MediaKind.Image)
    {
        var id = MediaId.New();
        var key = StorageKey.ForOriginal(kind, id.Value, FileExtension.FromFileName("pixel.png"), Clock.UtcNow);

        var asset = MediaAsset.Record(
            id,
            uploader ?? UserId.New(),
            kind,
            StorageLocation.Create(provider, "box", key),
            MediaContentType.Create("image/png"),
            SafeFileName.Create(fileName),
            ByteSize.FromBytes(Pixel.Length),
            ContentHash.Compute(Pixel)).Value;

        // An owner of its own: one instance held by two aggregates is one owned entity to EF.
        if (owner is not null && asset.AttachTo(Copy(owner), MediaReferenceRoles.Gallery).IsFailure)
        {
            throw new InvalidOperationException("The test asset could not be claimed.");
        }

        return asset;
    }

    /// <summary>The same owner, as an instance of its own. See <see cref="Asset"/>.</summary>
    public static MediaOwner Copy(MediaOwner owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        return MediaOwner.Create(owner.Type, owner.Id);
    }

    public void Dispose() => _connection.Dispose();
}

/// <summary>Keys EF's model cache on this host as well as the context type. See the host's summary.</summary>
internal sealed class MediaErasureTestModelCacheKeyFactory : IModelCacheKeyFactory
{
    public object Create(DbContext context, bool designTime)
    {
        ArgumentNullException.ThrowIfNull(context);

        return (context.GetType(), "media-erasure-test", designTime);
    }
}
