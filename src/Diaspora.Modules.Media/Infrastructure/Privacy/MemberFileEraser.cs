using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Infrastructure.Platform;
using Diaspora.Modules.Media.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Media.Infrastructure.Privacy;

/// <summary>
/// Deletes the files another module names by reference, for the erasure of the member who uploaded them
/// (23 Dec 2026, PR 6).
/// <para>
/// <b>It takes what this module's own erasure would take, and nothing else</b>
/// (<see cref="MediaDataErasureProvider.GoesWithItsUploader"/>). One rule for both, so a file is never safe from one
/// and lost to the other. What this adds is the order: Trust deletes the files of an identity check before the check
/// that names them, and answers for them on its own line of the receipt.
/// </para>
/// <para>
/// <b>A reference is read as <see cref="MediaStorageService"/> reads it, and followed to the file's row wherever there
/// is one.</b> A key this module gave out says which row it belongs to, so it is held to the same rule as the row's
/// identifier. Only an object no row describes is deleted by its key alone.
/// </para>
/// </summary>
public sealed class MemberFileEraser : IMemberFileEraser
{
    /// <summary>The parts of an upload. They belong to its session, which goes with their other uploads.</summary>
    private const string UploadParts = "uploads/";

    private readonly IMediaAssetsForErasure _assets;
    private readonly MediaEraser _eraser;
    private readonly StorageProviderRegistry _storage;
    private readonly MediaStorageOptions _options;

    public MemberFileEraser(
        IMediaAssetsForErasure assets,
        MediaEraser eraser,
        StorageProviderRegistry storage,
        IOptions<MediaStorageOptions> options)
    {
        ArgumentNullException.ThrowIfNull(assets);
        ArgumentNullException.ThrowIfNull(eraser);
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(options);

        _assets = assets;
        _eraser = eraser;
        _storage = storage;
        _options = options.Value;
    }

    public async Task<int> EraseUploadedByAsync(
        Guid uploaderId, IReadOnlyCollection<string> references, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(references);

        var uploader = UserId.From(uploaderId);
        var named = references.Select(Read).OfType<Reference>().Distinct().ToList();

        var assets = await _assets.GetManyIncludingDeletedAsync(
            named.Select(reference => reference.Asset).OfType<MediaId>().Distinct().ToList(), cancellationToken);
        var recorded = assets.Select(asset => asset.Id).ToHashSet();
        var theirs = assets
            .Where(asset => asset.UploadedBy == uploader && MediaDataErasureProvider.GoesWithItsUploader(asset))
            .ToList();

        // First, because it refuses before it deletes anything when a file is out of reach.
        if (theirs.Count > 0)
        {
            await _eraser.EraseForMemberAsync(theirs, [], [], cancellationToken);
        }

        var deleted = theirs.Count;

        foreach (var key in named
                     .Where(reference => reference.Asset is null || !recorded.Contains(reference.Asset))
                     .Select(reference => reference.Key)
                     .OfType<StorageKey>()
                     .Distinct())
        {
            if (await _storage.Default.ExistsAsync(_options.Container, key, cancellationToken))
            {
                await _storage.Default.DeleteAsync(_options.Container, key, cancellationToken);
                deleted++;
            }
        }

        return deleted;
    }

    /// <summary>What one reference leads to, or null when it leads to nothing that can be deleted here.</summary>
    private static Reference? Read(string reference)
    {
        if (MediaStorageService.TryParseMediaId(reference) is { } asset)
        {
            return new Reference(asset, Key: null);
        }

        var key = StorageKey.TryCreate(reference);

        return key.IsFailure || key.Value.Value.StartsWith(UploadParts, StringComparison.OrdinalIgnoreCase)
            ? null
            : new Reference(AssetOf(key.Value), key.Value);
    }

    /// <summary>The asset a key belongs to: the folder a file is stored in is named after it.</summary>
    private static MediaId? AssetOf(StorageKey key) =>
        Guid.TryParse(key.Prefix[(key.Prefix.LastIndexOf('/') + 1)..], out var id) ? MediaId.From(id) : null;

    /// <summary>A row, an object, or an object that may have a row.</summary>
    private sealed record Reference(MediaId? Asset, StorageKey? Key);
}
