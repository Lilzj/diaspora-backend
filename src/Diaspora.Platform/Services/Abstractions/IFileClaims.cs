using Diaspora.Contracts.Media.V1;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Platform.Services.Abstractions;

/// <summary>
/// Keeps the files that a module's rows name, for as long as they name them (23 Dec 2026).
/// <para>
/// <b>An upload nothing has claimed is deleted after two days.</b> A module that stores the identifier of a file claims
/// the file here, in the save that stores the row. It lets go of what the row no longer names, and deletes what the
/// row held when the row goes for good.
/// </para>
/// <para>
/// <b>Why the platform declares it.</b> Media keeps the files, and not every module may use Media: Financial uses no
/// other module at all. One that may calls the same operations through <c>IMediaAttachments</c>, which extends this.
/// </para>
/// <para>
/// <b>Two more things go with a claim.</b> A file opens for nobody but whoever uploaded it until the module says who
/// else may see it (<see cref="IFileAudience"/>). And the module says which files its rows name
/// (<c>IFilesInUse</c>), which is how one that was stored before its module claimed anything is kept.
/// </para>
/// <para>
/// What staff will look at is kept through <c>IReviewFileKeeper</c> instead. A review may name a file that something
/// else holds already, and lets go of it when nobody needs it any more, which is not when the row stops naming it.
/// </para>
/// <para>
/// <b>Nothing here saves.</b> The caller's own save writes the row and its files together, or neither.
/// </para>
/// </summary>
public interface IFileClaims
{
    /// <summary>
    /// Claims every upload one row names, in the same save as the row: all of them, or none.
    /// <para>
    /// <b>Call it before the row is saved, and return its refusal</b>, which tells the member in a sentence what to do.
    /// It changes nothing when it refuses, and saves nothing when it does not.
    /// </para>
    /// <para>
    /// The caller has authorised the member already. Whose file it is is checked here, for the member it is told.
    /// </para>
    /// </summary>
    /// <param name="memberId">
    /// Who names them. Each has to be their own upload, or one they were given to manage.
    /// </param>
    /// <param name="ownerType">What kind of thing holds them from now on.</param>
    /// <param name="ownerId">Which one.</param>
    /// <param name="files">
    /// Each upload, and what it is there, from <see cref="MediaReferenceRoles"/> or the module's own list.
    /// </param>
    /// <param name="cancellationToken">The usual.</param>
    Task<Result> ClaimWithRowAsync(
        Guid memberId,
        MediaOwnerType ownerType,
        Guid ownerId,
        IReadOnlyDictionary<Guid, string> files,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of what a row no longer names, in the same save as the row: a logo that was replaced, a document that
    /// was taken off a draft. The sweep that collects uploads nothing has claimed deletes them.
    /// </summary>
    /// <param name="ownerType">What kind of thing held them. One whose row names everything it holds.</param>
    /// <param name="ownerId">Which one.</param>
    /// <param name="stillNamed">The ones the row names now.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>How many were let go of.</returns>
    Task<int> ReleaseWithRowAsync(
        MediaOwnerType ownerType,
        Guid ownerId,
        IReadOnlyCollection<Guid> stillNamed,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes every file one thing holds, and its collections, for the erasure that deletes the thing: the stored
    /// files at once, and what is recorded about them with the caller's next save.
    /// <para>
    /// Call it before the rows that held them go. It is safe to call twice.
    /// </para>
    /// </summary>
    /// <param name="ownerType">
    /// What owns them. Never <see cref="MediaOwnerType.Unassigned"/>: unclaimed uploads belong to nobody yet, and
    /// erasing "everything unassigned" would erase every member's unfinished upload.
    /// </param>
    /// <param name="ownerId">Which one.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>How many files were erased. Zero on a second run.</returns>
    /// <exception cref="InvalidOperationException">
    /// A file lives with a storage provider this host does not have. Nothing was deleted or staged.
    /// </exception>
    Task<int> EraseForOwnerAsync(
        MediaOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken = default);
}
