using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Media.Domain.Assets;

/// <summary>
/// The assets an erasure removes, deleted ones included (21 Dec 2026).
/// <para>
/// <b>Why deleted ones too.</b> A member who deleted a photograph soft-deleted it: the row kept the file
/// name, the caption and the alt text, and the bytes stayed in storage until a sweeper that never ran
/// came for them. An erasure that read through the soft-delete filter would leave every one of those
/// behind and report the member's media gone.
/// </para>
/// <para>
/// Both reads load the variants and grants, so the purge removes the rows they own as part of the same
/// tracked delete rather than relying on the database's cascade. A role of its own rather than two more
/// members on <see cref="IMediaAssetRepository"/>, which would take it past the platform's ceiling for
/// one repository; the asset repository answers both.
/// </para>
/// </summary>
public interface IMediaAssetsForErasure
{
    /// <summary>These assets, deleted ones included, tracked.</summary>
    Task<IReadOnlyList<MediaAsset>> GetManyIncludingDeletedAsync(
        IReadOnlyCollection<MediaId> ids, CancellationToken cancellationToken = default);

    /// <summary>Every asset one owning entity holds, deleted ones included, tracked.</summary>
    Task<IReadOnlyList<MediaAsset>> GetByOwnerIncludingDeletedAsync(
        MediaOwner owner, CancellationToken cancellationToken = default);
}
