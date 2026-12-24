using Diaspora.Application.Abstractions;
using Diaspora.Modules.Media.Application.Mapping;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Modules.Media.Observability;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Assets;

/// <summary>
/// Serves an asset's bytes, after deciding — twice — that the caller may have them.
/// <para>
/// <b>A signed token establishes who the caller is; it is not a bypass.</b> When one is presented
/// and verifies, the caller's identity is settled — that is the whole job of the signature, and
/// the request carrying it is an image load with no <c>Authorization</c> header on it. What the
/// signature cannot vouch for is anything that happened after it was minted, so an asset
/// quarantined, deleted, or detached from a withdrawn listing since is still refused. That is the
/// property a provider-presigned URL cannot offer, and the reason this module mints its own.
/// </para>
/// <para>
/// <b>This used to demand both, and the result was that neither worked.</b> A verified signature
/// was followed by a full <c>CanReadContentAsync</c>, which re-derives the caller from the
/// request — nobody, on an image load. So every signed URL for a private asset answered 403,
/// including one the owner had just minted for themselves, and no listing photograph rendered on
/// any device.
/// </para>
/// <para>
/// Falls back to the original when a requested rendition does not exist. A client asking for a
/// thumbnail on a deployment with no image codec gets a picture — larger than it wanted —
/// rather than a broken image. Degrading in quality beats degrading in function.
/// </para>
/// </summary>
public sealed class GetMediaContentQueryHandler
    : IQueryHandler<GetMediaContentQuery, MediaContentResult>
{
    /// <summary>The last second that a date can hold.</summary>
    private static readonly long LastSecond = DateTimeOffset.MaxValue.ToUnixTimeSeconds();

    private readonly IMediaAssetRepository _assets;
    private readonly MediaAccessGuard _guard;
    private readonly SignedUrlFactory _signedUrls;
    private readonly StorageProviderRegistry _storage;
    private readonly ICurrentUser _currentUser;

    public GetMediaContentQueryHandler(
        IMediaAssetRepository assets,
        MediaAccessGuard guard,
        SignedUrlFactory signedUrls,
        StorageProviderRegistry storage,
        ICurrentUser currentUser)
    {
        _assets = assets;
        _guard = guard;
        _signedUrls = signedUrls;
        _storage = storage;
        _currentUser = currentUser;
    }

    public async Task<Result<MediaContentResult>> Handle(
        GetMediaContentQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var mediaId = MediaId.From(request.MediaId);

        var purpose = MediaWireNames.ParseOrDefault(
            request.Variant, MediaVariantPurpose.Original);

        SignedMediaToken? token = null;

        if (!string.IsNullOrWhiteSpace(request.Signature))
        {
            token = new SignedMediaToken
            {
                MediaId = mediaId,
                Purpose = purpose,
                Audience = request.AudienceUserId is { } id ? UserId.From(id) : null,
                ExpiresAt = ReadExpiry(request.ExpiresAtUnixSeconds),
                Signature = request.Signature
            };

            // Before the file is looked up (23 Dec 2026). A link that is not one of ours is refused the same
            // way whether or not there is such a file, or its refusal would say which.
            var valid = _signedUrls.Validate(token, _currentUser.UserId);

            if (valid.IsFailure)
            {
                return Result.Failure<MediaContentResult>(valid.Error);
            }
        }

        var asset = await _assets.GetAsync(mediaId, cancellationToken);

        if (asset is null)
        {
            return Result.Failure<MediaContentResult>(MediaErrors.AssetNotFound);
        }

        if (token is not null)
        {
            // The signature answers "who". This answers "is it still servable" — quarantine,
            // deletion and a vertical's withdrawal all post-date the token. An unbound token
            // names no audience, and `null` is the honest caller for it: the bytes are served on
            // the strength of the link, not of an identity nobody presented.
            var servable = await _guard.CanServeSignedAsync(
                asset, token.Audience, cancellationToken);

            if (servable.IsFailure)
            {
                return Result.Failure<MediaContentResult>(servable.Error);
            }
        }
        else
        {
            // No token: the caller must be able to read it on their own authority.
            var allowed = await _guard.CanReadContentAsync(asset, cancellationToken);

            if (allowed.IsFailure)
            {
                return Result.Failure<MediaContentResult>(allowed.Error);
            }
        }

        var variant = purpose is MediaVariantPurpose.Original ? null : asset.FindVariant(purpose);

        var location = variant?.Location ?? asset.Location;
        var contentType = variant?.ContentType ?? asset.ContentType;
        var length = variant?.Size.Bytes ?? asset.Size.Bytes;

        var provider = _storage.Resolve(location.Provider);

        if (provider.IsFailure)
        {
            return Result.Failure<MediaContentResult>(provider.Error);
        }

        var stream = request.RangeOffset > 0 || request.RangeLength is not null
            ? await provider.Value.OpenRangeAsync(
                location.Container, location.Key, request.RangeOffset, request.RangeLength,
                cancellationToken)
            : await provider.Value.OpenReadAsync(
                location.Container, location.Key, cancellationToken);

        if (stream is null)
        {
            return Result.Failure<MediaContentResult>(MediaErrors.StorageObjectMissing);
        }

        MediaTelemetry.BytesServed.Add(length,
            new KeyValuePair<string, object?>("variant", MediaWireNames.ToWire(purpose)));

        return Result.Success(new MediaContentResult(
            stream,
            contentType.Value,
            asset.FileName.Value,
            variant?.Size.Bytes ?? asset.Size.Bytes,

            // Derived from the content hash rather than from the provider, so it survives a
            // storage migration and is identical across instances.
            asset.Hash.ToEntityTag(),
            asset.Visibility is MediaVisibility.Public,
            asset.ModifiedAt ?? asset.CreatedAt));
    }

    /// <summary>
    /// When a link says that it ends. A number that is no date was never in a link of ours. It is read as a missing one
    /// is, as a time long past, and the signature does not fit that either.
    /// </summary>
    private static DateTimeOffset ReadExpiry(long? unixSeconds) =>
        unixSeconds is { } seconds && seconds > 0 && seconds <= LastSecond
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.UnixEpoch;
}
