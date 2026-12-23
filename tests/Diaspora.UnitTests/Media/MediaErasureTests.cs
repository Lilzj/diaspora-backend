using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Processing;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Media deleted for good — 21 Dec 2026. Until this nothing on the platform could: Media's only delete
/// was soft, and the sweeper meant to collect the bytes never ran its pass. The stored files go first and
/// the rows with the caller's save; whatever names an asset without a foreign key goes with it; an owner's
/// erasure touches nobody else's media; and a second run finds nothing left.
/// </summary>
public sealed class MediaErasureTests
{
    [Fact]
    public async Task The_files_go_before_the_rows()
    {
        using var host = new MediaErasureTestHost();
        var owner = MediaOwner.Create(MediaOwnerType.MarketplaceListing, Guid.NewGuid());
        var first = host.Asset(owner);
        var second = host.Asset(owner);
        host.Seed(first, second);

        using var context = host.NewContext();

        // At each file's delete: the rows stored, and the asset rows staged for deletion on the caller's
        // unit of work. A row staged before its file is gone is one a caller who saves after a failure
        // would delete with its file still stored.
        var whenAFileWent = new List<(int Stored, int Staged)>();
        host.Storage.OnDelete = _ => whenAFileWent.Add((
            host.AssetRows(),
            context.ChangeTracker.Entries<MediaAsset>().Count(entry => entry.State == EntityState.Deleted)));

        (await host.Eraser(context).EraseAsync([first.Id, second.Id], CancellationToken.None)).Should().Be(2);

        host.Storage.DeletedPrefixes.Should().BeEquivalentTo(new[] { first.Location.Key.Prefix, second.Location.Key.Prefix });
        whenAFileWent.Should().Equal(new[] { (2, 0), (2, 0) },
            "each file went while both rows were stored, and before either was staged for deletion");
        host.AssetRows().Should().Be(2, "the rows are staged on the caller's unit of work, not saved by the eraser");

        await context.SaveChangesAsync();

        host.AssetRows().Should().Be(0);
    }

    [Fact]
    public async Task A_storage_failure_leaves_every_row_for_the_next_run_to_finish()
    {
        using var host = new MediaErasureTestHost();
        var owner = MediaOwner.Create(MediaOwnerType.Guide, Guid.NewGuid());
        var first = host.Asset(owner);
        var second = host.Asset(owner);
        host.Seed(first, second);

        host.Storage.FailOnCall = 2;

        using (var context = host.NewContext())
        {
            var erasing = () => host.Eraser(context).EraseForOwnerAsync(owner, CancellationToken.None);

            await erasing.Should().ThrowAsync<IOException>();

            // What an erasure's caller does after a provider throws: it saves the shared context anyway.
            await context.SaveChangesAsync();
        }

        host.AssetRows().Should().Be(2, "nothing was staged before every file had gone");

        host.Storage.FailOnCall = null;

        using (var context = host.NewContext())
        {
            (await host.Eraser(context).EraseForOwnerAsync(owner, CancellationToken.None)).Should().Be(2);
            await context.SaveChangesAsync();
        }

        host.AssetRows().Should().Be(0, "the second run finished the job");
    }

    [Fact]
    public async Task Media_stored_with_a_provider_this_host_lacks_is_refused_before_anything_is_deleted()
    {
        using var host = new MediaErasureTestHost();
        var reachable = host.Asset();
        var stranded = host.Asset(provider: "retired-bucket");
        host.Seed(reachable, stranded);

        using var context = host.NewContext();

        var erasing = () => host.Eraser(context).EraseAsync([reachable.Id, stranded.Id], CancellationToken.None);

        (await erasing.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain("retired-bucket");

        host.Storage.DeletedPrefixes.Should().BeEmpty("no file is touched until every one can be");

        await context.SaveChangesAsync();
        host.AssetRows().Should().Be(2);
    }

    [Fact]
    public async Task Erasing_an_owner_takes_its_media_deleted_ones_included_and_nobody_elses()
    {
        using var host = new MediaErasureTestHost();
        var owner = MediaOwner.Create(MediaOwnerType.HousingListing, Guid.NewGuid());
        var neighbour = MediaOwner.Create(MediaOwnerType.HousingListing, Guid.NewGuid());

        var live = host.Asset(owner);
        var deletedEarlier = host.Asset(owner);
        var theirs = host.Asset(neighbour);

        var ownersGallery = Gallery(owner, live, deletedEarlier);
        var neighboursGallery = Gallery(neighbour, theirs, live);
        var job = ProcessingJob.Plan(live.Id, [ProcessingOperation.ExtractMetadata]);
        var session = CompletedSession(live);

        host.Seed(live, deletedEarlier, theirs, ownersGallery, neighboursGallery, job, session);

        // Deleted by the member long before the erasure: the row still holds the file name.
        using (var context = host.NewContext())
        {
            var asset = await context.Set<MediaAsset>().SingleAsync(row => row.Id == deletedEarlier.Id);
            asset.Delete(asset.UploadedBy);
            context.Remove(asset);
            await context.SaveChangesAsync();
        }

        using (var context = host.NewContext())
        {
            (await host.Eraser(context).EraseForOwnerAsync(owner, CancellationToken.None)).Should().Be(2);
            await context.SaveChangesAsync();
        }

        host.Storage.DeletedPrefixes.Should().BeEquivalentTo(new[]
        {
            live.Location.Key.Prefix,
            deletedEarlier.Location.Key.Prefix,
            StorageKey.UploadPrefix(session.Id.Value)
        });

        using var check = host.NewContext();

        (await check.Set<MediaAsset>().IgnoreQueryFilters().Select(row => row.Id).ToListAsync())
            .Should().Equal([theirs.Id], "only the owner's assets went, the one deleted earlier with them");

        (await check.Set<MediaCollection>().Include(row => row.Items).ToListAsync())
            .Should().ContainSingle("the owner's own gallery went whole")
            .Which.Items.Select(item => item.MediaId).Should().Equal([theirs.Id],
                "the neighbour's gallery lost its placement of the erased photograph and nothing else");

        (await check.Set<ProcessingJob>().CountAsync()).Should().Be(0);
        (await check.Set<UploadSession>().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_second_run_reports_nothing_left()
    {
        using var host = new MediaErasureTestHost();
        var owner = MediaOwner.Create(MediaOwnerType.Event, Guid.NewGuid());
        var asset = host.Asset(owner);
        host.Seed(asset);

        using (var context = host.NewContext())
        {
            (await host.Eraser(context).EraseForOwnerAsync(owner, CancellationToken.None)).Should().Be(1);
            await context.SaveChangesAsync();
        }

        using (var context = host.NewContext())
        {
            (await host.Eraser(context).EraseForOwnerAsync(owner, CancellationToken.None)).Should().Be(0);
            (await host.Eraser(context).EraseAsync([asset.Id], CancellationToken.None)).Should().Be(0);
        }

        host.Storage.DeletedPrefixes.Should().ContainSingle("the second run had no file left to delete");
    }

    [Fact]
    public async Task The_sweepers_pass_keeps_an_asset_the_store_would_not_let_go_of_and_erases_the_rest()
    {
        using var host = new MediaErasureTestHost();
        var stubborn = host.Asset();
        var stranded = host.Asset(provider: "retired-bucket");
        var ordinary = host.Asset();
        host.Seed(stubborn, stranded, ordinary);

        host.Storage.FailOnCall = 1;

        using (var context = host.NewContext())
        {
            var batch = await context.Set<MediaAsset>()
                .Where(row => row.Id == stubborn.Id || row.Id == stranded.Id || row.Id == ordinary.Id)
                .ToListAsync();

            var ordered = new[] { stubborn, stranded, ordinary }.Select(seeded => batch.Single(row => row.Id == seeded.Id)).ToList();

            (await host.Eraser(context).EraseDeletedAsync(ordered, CancellationToken.None))
                .Should().Be((1, 1), "one erased, one out of reach, and the one that failed is neither");

            await context.SaveChangesAsync();
        }

        using var check = host.NewContext();

        (await check.Set<MediaAsset>().IgnoreQueryFilters().Select(row => row.Id).ToListAsync())
            .Should().BeEquivalentTo(new[] { stubborn.Id, stranded.Id },
                "the failed asset and the unreachable one keep their rows for the next pass");

        host.Storage.DeletedPrefixes.Should().Equal(ordinary.Location.Key.Prefix);
    }

    [Fact]
    public async Task Unclaimed_uploads_cannot_be_erased_as_an_owner()
    {
        using var host = new MediaErasureTestHost();
        using var context = host.NewContext();

        var attachments = new MediaAttachments(
            Substitute.For<ISender>(),
            host.Eraser(context),
            new MediaClaims(Substitute.For<IMediaAssetRepository>(), Substitute.For<IClock>()));

        var erasing = () => attachments.EraseForOwnerAsync(MediaOwnerType.Unassigned, Guid.Empty);

        await erasing.Should().ThrowAsync<ArgumentException>(
            "erasing \"everything unassigned\" would erase every member's unfinished upload");
    }

    private static MediaCollection Gallery(MediaOwner owner, params MediaAsset[] assets)
    {
        var gallery = MediaCollection.Create(
            MediaCollectionKind.Gallery, MediaErasureTestHost.Copy(owner), UserId.New()).Value;

        foreach (var asset in assets)
        {
            gallery.Add(asset.Id);
        }

        return gallery;
    }

    /// <summary>The direct upload that produced <paramref name="asset"/>, completed.</summary>
    private static UploadSession CompletedSession(MediaAsset asset)
    {
        var now = DateTimeOffset.UtcNow;
        var size = ByteSize.FromBytes(MediaErasureTestHost.Pixel.Length);
        var hash = ContentHash.Compute(MediaErasureTestHost.Pixel);

        var session = UploadSession.Start(
            asset.UploadedBy,
            MediaKind.Image,
            MediaContentType.Create("image/png"),
            SafeFileName.Create("pixel.png"),
            size,
            declaredHash: null,
            RecordingStorageProvider.ProviderName,
            "box",
            now).Value;

        session.ReceiveChunk(1, size, hash, StorageKey.ForUploadPart(session.Id.Value, 1), now).IsSuccess.Should().BeTrue();
        session.Complete(asset.Id, hash, size).IsSuccess.Should().BeTrue();

        return session;
    }
}
