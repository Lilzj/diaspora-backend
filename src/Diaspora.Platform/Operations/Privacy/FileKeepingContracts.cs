using Diaspora.Contracts.Media.V1;

namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// Keeps the files a member sends with something that staff will look at, for as long as somebody may still have to
/// look at them (23 Dec 2026).
/// <para>
/// <b>An upload nothing has claimed is deleted after two days.</b> A review can wait longer than that. What a member
/// sent with it was named by the review and claimed by nobody, so the reviewer opened a check without its documents.
/// </para>
/// <para>
/// <b>Why the platform declares it.</b> As for <see cref="IMemberFileEraser"/>: a module that may use Media claims its
/// files through the attachments port, and Trust comes before Media in the order modules build on each other.
/// </para>
/// <para>
/// <b>A host may have none.</b> A caller takes them as a list. One that is given files and nobody to keep them fails,
/// rather than taking in a check that will lose its documents.
/// </para>
/// <para>
/// Everything here is staged on the caller's unit of work and saved with it, so a review and what it holds are written
/// together or not at all.
/// </para>
/// </summary>
public interface IReviewFileKeeper
{
    /// <summary>
    /// Keeps files for one review: all of them, or none.
    /// <para>
    /// A file of the member's that something else already keeps stays where it is. A second check may name what the
    /// first one sent, and an upload belongs to one thing at a time.
    /// </para>
    /// <para>
    /// A file that was uploaded for an appeal is kept for an appeal only (24 Dec 2026). A suspended member may ask for a
    /// check, and may add photos to nothing but their appeal.
    /// </para>
    /// </summary>
    /// <param name="reviewId">The check or the appeal they came with.</param>
    /// <param name="uploadedBy">The member who sends them. Every one has to be their own upload.</param>
    /// <param name="mediaIds">The uploads.</param>
    /// <param name="isAppeal">Whether the review is an appeal, and not a check.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>
    /// False when one of them is not this member's upload, is gone, or is for an appeal and this is not one. Nothing is
    /// kept then.
    /// </returns>
    Task<bool> KeepAsync(
        Guid reviewId,
        Guid uploadedBy,
        IReadOnlyCollection<Guid> mediaIds,
        bool isAppeal,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// What is kept for reviews and was uploaded before a date, oldest first. A page at a time: what is still needed
    /// stays at the front of the list, so a caller that lets go of the rest skips what it has left there.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListKeptAsync(
        DateTimeOffset uploadedBefore, int skip, int take, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of files no review needs any more. They become uploads nothing has claimed, and the sweep that collects
    /// those deletes them. A file that is not kept for a review is left alone.
    /// </summary>
    /// <returns>How many were let go of.</returns>
    Task<int> LetGoAsync(IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default);
}

/// <summary>
/// Says which uploads a module's own rows still name, before the ones nothing has claimed are deleted (23 Dec 2026).
/// <para>
/// <b>The last look.</b> A file is safe because it was claimed, and claiming is something every module has to remember.
/// Several kinds of file never were. What a row still names is claimed now instead of deleted, whether it was saved
/// before its module learned to claim or a claim went wrong since.
/// </para>
/// <para>
/// A module answers for what it needs now. A file it names and no longer needs is not in the answer.
/// </para>
/// </summary>
public interface IFilesInUse
{
    /// <summary>Those of these uploads that a row of this module's names and still needs.</summary>
    Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default);
}

/// <summary>An upload one module's row names.</summary>
/// <param name="MediaId">The upload.</param>
/// <param name="OwnerType">What kind of thing names it.</param>
/// <param name="OwnerId">Which one.</param>
/// <param name="Role">What it is there, from <see cref="MediaReferenceRoles"/> or the module's own list.</param>
/// <param name="Members">
/// Whose upload it may be. A row holds what a client sent, so a file somebody else uploaded is not claimed for it.
/// </param>
public sealed record FileInUse(
    Guid MediaId, MediaOwnerType OwnerType, Guid OwnerId, string Role, IReadOnlyCollection<Guid> Members);
