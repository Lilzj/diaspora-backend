using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Processing;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// Deletes media for good: the stored files first, then the rows (21 Dec 2026).
/// <para>
/// <b>Until this, nothing on the platform could.</b> Media's only delete was soft, the sweeper that was
/// to collect the bytes afterwards never ran its pass, and a module erasing a member's listing had no
/// way to take the photographs with it. This is that way, for <c>IMediaAttachments</c>, and the
/// sweeper's pass over what members deleted.
/// </para>
/// <para>
/// <b>Files first, rows second, as everywhere in this module.</b> A row removed before its file leaves an
/// object nothing will ever look for again, so an asset's files — its original and renditions, and the
/// staged parts of the upload that produced it — are deleted before anything about it is staged, and the
/// rows go only with the caller's save. Deleting a file that is already gone does nothing, so a run that
/// failed halfway is finished by the next one.
/// </para>
/// <para>
/// <b>What else goes with an asset.</b> Its variants and grants, which it owns. And three things that
/// name it by identifier with nothing in the database tying them to it: the collections that place it,
/// which lose the placement rather than show a photograph that is gone; its processing jobs; and the
/// upload session that produced it. An owner's own collections go whole when the owner's media does.
/// </para>
/// <para>
/// <b>Two callers, two ways to fail.</b> An erasure is all or nothing: it refuses before deleting
/// anything when a file is out of reach, and a store that fails halfway fails the erasure, which is tried
/// again. The sweeper's pass goes asset by asset: one asset the store will not let go of keeps its row for
/// the next pass, and the rest of the batch goes on.
/// </para>
/// <para>
/// <b>Nothing is saved here.</b> The deletes are staged on the caller's context through
/// <see cref="IErasurePurge"/>, the same unit of work as the rest of what the caller changed.
/// </para>
/// </summary>
public sealed class MediaEraser
{
    private readonly IMediaAssetsForErasure _assets;
    private readonly IMediaCollectionRepository _collections;
    private readonly IProcessingJobRepository _jobs;
    private readonly IUploadSessionRepository _sessions;
    private readonly StorageProviderRegistry _storage;
    private readonly IErasurePurge _purge;
    private readonly ILogger<MediaEraser> _logger;

    public MediaEraser(
        IMediaAssetsForErasure assets,
        IMediaCollectionRepository collections,
        IProcessingJobRepository jobs,
        IUploadSessionRepository sessions,
        StorageProviderRegistry storage,
        IErasurePurge purge,
        ILogger<MediaEraser> logger)
    {
        _assets = assets;
        _collections = collections;
        _jobs = jobs;
        _sessions = sessions;
        _storage = storage;
        _purge = purge;
        _logger = logger;
    }

    /// <summary>
    /// Erases these assets, deleted ones included. Returns how many were erased: zero on a second run.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A file lives with a storage provider this host no longer has. Thrown before any file is deleted
    /// or any row staged, so the failure costs nothing and the erasure can be finished once the provider
    /// is back.
    /// </exception>
    public async Task<int> EraseAsync(IReadOnlyCollection<MediaId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ids);

        var assets = await _assets.GetManyIncludingDeletedAsync(ids, cancellationToken);

        return await EraseAllAsync(assets, [], [], cancellationToken);
    }

    /// <summary>
    /// Erases those of these assets one member uploaded, deleted ones included, and leaves the rest.
    /// Returns how many were erased: zero on a second run.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="EraseAsync"/>.</exception>
    public async Task<int> EraseUploadedByAsync(
        UserId uploader, IReadOnlyCollection<MediaId> ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(uploader);
        ArgumentNullException.ThrowIfNull(ids);

        var assets = await _assets.GetManyIncludingDeletedAsync(ids, cancellationToken);

        return await EraseAllAsync(
            [.. assets.Where(asset => asset.UploadedBy == uploader)], [], [], cancellationToken);
    }

    /// <summary>
    /// Erases every asset one owning entity holds, deleted ones included, and the owner's collections.
    /// Returns how many assets were erased: zero on a second run.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="EraseAsync"/>.</exception>
    public async Task<int> EraseForOwnerAsync(MediaOwner owner, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var assets = await _assets.GetByOwnerIncludingDeletedAsync(owner, cancellationToken);
        var collections = await _collections.ListForOwnerAsync(owner, cancellationToken);

        return await EraseAllAsync(assets, collections, [], cancellationToken);
    }

    /// <summary>
    /// Erases what a member's own erasure takes with them (22 Dec 2026): these files, these collections, and
    /// these uploads, finished or not, with whatever parts are still staged for them.
    /// </summary>
    /// <exception cref="InvalidOperationException">As <see cref="EraseAsync"/>.</exception>
    public Task EraseForMemberAsync(
        IReadOnlyList<MediaAsset> assets,
        IReadOnlyList<MediaCollection> collections,
        IReadOnlyList<UploadSession> uploads,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(collections);
        ArgumentNullException.ThrowIfNull(uploads);

        return EraseAllAsync(assets, collections, uploads, cancellationToken);
    }

    /// <summary>
    /// The sweeper's pass over deleted assets past their grace: the same work, asset by asset.
    /// <para>
    /// An asset whose storage provider this host no longer has is left as it is — its row is the only
    /// record of where the file lives — and counted, so the sweeper can say so. An asset whose files the
    /// store fails to delete is left as well, and logged; the next pass tries it again. Neither holds up
    /// the rest of the batch, nor the sweeper's other passes, which save in the same unit of work.
    /// </para>
    /// </summary>
    public async Task<(int Erased, int Unreachable)> EraseDeletedAsync(
        IReadOnlyList<MediaAsset> assets, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assets);

        var sessions = await SessionsForAsync(assets, cancellationToken);
        var erased = new List<MediaAsset>(assets.Count);
        var unreachable = 0;

        foreach (var asset in assets)
        {
            if (ProviderFor(asset) is not { } provider)
            {
                unreachable++;

                continue;
            }

            try
            {
                await DeleteFilesAsync(asset, provider, sessions[asset.Id], cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(
                    exception,
                    "The files of deleted media asset {MediaId} could not be removed. Its row is kept, and " +
                    "the next sweep tries again.",
                    asset.Id.Value);

                continue;
            }

            erased.Add(asset);
        }

        await StageAsync(erased, sessions, [], cancellationToken);

        return (erased.Count, unreachable);
    }

    private async Task<int> EraseAllAsync(
        IReadOnlyList<MediaAsset> assets,
        IReadOnlyList<MediaCollection> ownedCollections,
        IReadOnlyList<UploadSession> uploads,
        CancellationToken cancellationToken)
    {
        // Every provider resolved before a single file is touched. A host that can no longer reach where
        // a file lives cannot erase it, and has to say so before it has half done the job.
        var located = assets.Select(asset => (Asset: asset, Provider: ProviderFor(asset))).ToList();

        // The same for an upload that received parts and never became a file: they are all there is of it.
        var unreachable = located
            .Where(pair => pair.Provider is null)
            .Select(pair => pair.Asset.Location.Provider)
            .Concat(uploads
                .Where(upload => upload.Status is not UploadSessionStatus.Completed
                                 && upload.Chunks.Count > 0
                                 && _storage.Resolve(upload.StorageProvider).IsFailure)
                .Select(upload => upload.StorageProvider))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (unreachable.Count > 0)
        {
            throw new InvalidOperationException(
                $"Media stored with {string.Join(", ", unreachable)} cannot be erased: this host has no " +
                "such storage provider. Nothing was deleted.");
        }

        var sessions = await SessionsForAsync(assets, cancellationToken);

        foreach (var (asset, provider) in located)
        {
            await DeleteFilesAsync(asset, provider!, sessions[asset.Id], cancellationToken);
        }

        await DeletePartsAsync(uploads, cancellationToken);
        await StageAsync(assets, sessions, ownedCollections, cancellationToken);
        _purge.PurgeRange(uploads);

        return assets.Count;
    }

    /// <summary>The upload sessions that produced these assets, by asset.</summary>
    private async Task<ILookup<MediaId, UploadSession>> SessionsForAsync(
        IReadOnlyList<MediaAsset> assets, CancellationToken cancellationToken)
    {
        var sessions = await _sessions.ListForMediaAsync(
            assets.Select(asset => asset.Id).ToList(), cancellationToken);

        return sessions.ToLookup(session => session.MediaId!);
    }

    /// <summary>
    /// An asset's files: the prefix, not the key, so one call removes the original and every rendition;
    /// then the staged parts of the upload that produced it.
    /// </summary>
    private async Task DeleteFilesAsync(
        MediaAsset asset,
        IMediaStorageProvider provider,
        IEnumerable<UploadSession> sessions,
        CancellationToken cancellationToken)
    {
        await provider.DeletePrefixAsync(asset.Location.Container, asset.Location.Key.Prefix, cancellationToken);
        await DeletePartsAsync(sessions, cancellationToken);
    }

    /// <summary>
    /// The staged parts of these uploads. A completed one's were removed when it completed, so for those this
    /// is nearly always nothing — and nothing is what it costs to make sure.
    /// </summary>
    private async Task DeletePartsAsync(IEnumerable<UploadSession> uploads, CancellationToken cancellationToken)
    {
        foreach (var session in uploads)
        {
            if (_storage.Resolve(session.StorageProvider) is { IsSuccess: true } staging)
            {
                await staging.Value.DeletePrefixAsync(
                    session.StorageContainer,
                    StorageKey.UploadPrefix(session.Id.Value),
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// After the files, every staged delete: the placements, the jobs, the sessions, the owner's
    /// collections and the assets.
    /// </summary>
    private async Task StageAsync(
        IReadOnlyList<MediaAsset> assets,
        ILookup<MediaId, UploadSession> sessions,
        IReadOnlyList<MediaCollection> ownedCollections,
        CancellationToken cancellationToken)
    {
        if (assets.Count > 0)
        {
            var ids = assets.Select(asset => asset.Id).ToList();

            var jobs = await _jobs.ListForMediaAsync(ids, cancellationToken);
            var placing = await _collections.ListContainingAsync(ids, cancellationToken);

            foreach (var collection in placing.Where(candidate => !ownedCollections.Contains(candidate)))
            {
                foreach (var id in ids.Where(collection.Contains))
                {
                    collection.Remove(id);
                }
            }

            _purge.PurgeRange(ids.SelectMany(id => sessions[id]));
            _purge.PurgeRange(jobs);
        }

        _purge.PurgeRange(ownedCollections);
        _purge.PurgeRange(assets);
    }

    private IMediaStorageProvider? ProviderFor(MediaAsset asset) =>
        _storage.Resolve(asset.Location.Provider) is { IsSuccess: true } provider ? provider.Value : null;
}
