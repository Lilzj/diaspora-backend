using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Media.Infrastructure.Privacy;

/// <summary>
/// Keeps the files of a check or an appeal by claiming them for it (23 Dec 2026).
/// <para>
/// <b>Claimed, not left out of the sweep by their kind.</b> A photograph of a passport that somebody uploaded and never
/// sent has the same kind as one a reviewer is waiting for, and it still goes after two days.
/// </para>
/// <para>
/// <b>Everything a check holds is in one role</b>, <see cref="MediaReferenceRoles.VerificationEvidence"/>: shown to
/// nobody through what it belongs to, and deleted with the member who uploaded it. Which file is the selfie is the
/// check's to know.
/// </para>
/// </summary>
public sealed class ReviewFileKeeper : IReviewFileKeeper
{
    private readonly IMediaAssetRepository _assets;
    private readonly MediaClaims _claims;

    public ReviewFileKeeper(IMediaAssetRepository assets, MediaClaims claims)
    {
        _assets = assets;
        _claims = claims;
    }

    public async Task<bool> KeepAsync(
        Guid reviewId, Guid uploadedBy, IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var kept = await _claims.ClaimAsync(
            UserId.From(uploadedBy),
            MediaOwner.Create(MediaOwnerType.Verification, reviewId),
            mediaIds.Distinct().ToDictionary(id => id, _ => MediaReferenceRoles.VerificationEvidence),
            sharing: true,
            cancellationToken);

        return kept.IsSuccess;
    }

    public async Task<IReadOnlyList<Guid>> ListKeptAsync(
        DateTimeOffset uploadedBefore, int skip, int take, CancellationToken cancellationToken = default) =>
        [.. (await _assets.ListKeptForReviewAsync(uploadedBefore, skip, take, cancellationToken)).Select(id => id.Value)];

    public async Task<int> LetGoAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var kept = (await _assets.GetManyAsync([.. mediaIds.Distinct().Select(MediaId.From)], cancellationToken))
            .Where(IsKeptForReview)
            .ToList();

        kept.ForEach(asset => asset.Release());

        return kept.Count;
    }

    /// <summary>The same rule as the list above, for a caller that names a file it did not get from there.</summary>
    private static bool IsKeptForReview(MediaAsset asset) =>
        asset.Owner.IsAssigned &&
        (asset.Owner.Type == MediaOwnerType.Verification || asset.Role == MediaReferenceRoles.VerificationEvidence);
}
