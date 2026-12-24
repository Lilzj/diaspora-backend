using Diaspora.Modules.Media.Application.Mapping;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.Identifiers;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// Who arranges a collection, with which files, and what it shows to whom.
/// <para>
/// <b>Every collection handler comes through here</b> (23 Dec 2026), so there is one answer to each. Whoever may
/// change the thing that the files belong to arranges them, whoever made the collection; they place files that they
/// may manage themselves; and a reader sees the files that they could open one by one. The answers are
/// <see cref="MediaAccessGuard"/>'s, as for a single file.
/// </para>
/// <para>
/// <b>A refusal is reported as not-found</b>, as it is when somebody reads a file that is not theirs to see: "not
/// yours" would say that it is there.
/// </para>
/// </summary>
public sealed class MediaCollectionGate
{
    private readonly IMediaCollectionRepository _collections;
    private readonly IMediaAssetRepository _assets;
    private readonly MediaAccessGuard _guard;
    private readonly CollectionMapper _mapper;

    public MediaCollectionGate(
        IMediaCollectionRepository collections,
        IMediaAssetRepository assets,
        MediaAccessGuard guard,
        CollectionMapper mapper)
    {
        _collections = collections;
        _assets = assets;
        _guard = guard;
        _mapper = mapper;
    }

    /// <summary>The collection, confirmed as one that this caller arranges.</summary>
    public async Task<Result<MediaCollection>> LoadForChangeAsync(
        Guid collectionId, CancellationToken cancellationToken = default)
    {
        var collection = await _collections.GetAsync(MediaCollectionId.From(collectionId), cancellationToken);

        if (collection is null)
        {
            return Result.Failure<MediaCollection>(MediaErrors.CollectionNotFound);
        }

        var arranges = await RequireOwnerAsync(collection.Owner, cancellationToken);

        return arranges.IsSuccess
            ? Result.Success(collection)
            : Result.Failure<MediaCollection>(arranges.Error);
    }

    /// <summary>Confirms that this caller may change the thing, and so arranges the files that belong to it.</summary>
    public async Task<Result> RequireOwnerAsync(MediaOwner owner, CancellationToken cancellationToken = default)
    {
        var allowed = await _guard.CanManageOwnerAsync(owner, cancellationToken);

        return allowed.IsSuccess ? allowed : Result.Failure(MediaErrors.CollectionNotFound);
    }

    /// <summary>
    /// Confirms that each of these files is there and this caller's to use. One that is not refuses them all, and is
    /// not named.
    /// </summary>
    public async Task<Result> RequireFilesAsync(
        IReadOnlyCollection<MediaId> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var wanted = mediaIds.Distinct().ToList();

        // With their grants, which the lighter read leaves out: somebody a file was shared with may manage it too.
        var assets = await _assets.GetManyAsync(wanted, cancellationToken);
        var usable = assets.Count == wanted.Count;

        foreach (var asset in assets)
        {
            usable = usable && (await _guard.CanManageAsync(asset, cancellationToken)).IsSuccess;
        }

        return usable ? Result.Success() : Result.Failure(MediaErrors.AssetNotFound);
    }

    /// <summary>
    /// Puts the collection in the order that this caller gives for what it shows them. Of a file that it does not show
    /// them they are told nothing, so they are not asked where it goes.
    /// </summary>
    public async Task<Result> ReorderAsync(
        MediaCollection collection, IReadOnlyList<MediaId> order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        return collection.Reorder(order, (await FindShownAsync(collection, cancellationToken)).Keys);
    }

    /// <summary>
    /// The collection as this caller sees it: without the files that they could not open by themselves, for whoever
    /// arranges it too.
    /// <para>
    /// One query for every file in it, not one per item. A gallery of forty photographs is the exact shape that turns
    /// a naive implementation into forty round trips, and it is a shape a member chooses.
    /// </para>
    /// </summary>
    public async Task<MediaCollectionResponse> ShowAsync(
        MediaCollection collection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(collection);

        return _mapper.ToResponse(collection, await FindShownAsync(collection, cancellationToken));
    }

    private async Task<Dictionary<MediaId, MediaAsset>> FindShownAsync(
        MediaCollection collection, CancellationToken cancellationToken)
    {
        var assets = await _assets.GetManyAsync(
            collection.Items.Select(item => item.MediaId).ToList(), cancellationToken);

        var shown = new Dictionary<MediaId, MediaAsset>();

        foreach (var asset in assets)
        {
            if ((await _guard.CanReadMetadataAsync(asset, cancellationToken)).IsSuccess)
            {
                shown[asset.Id] = asset;
            }
        }

        return shown;
    }
}
