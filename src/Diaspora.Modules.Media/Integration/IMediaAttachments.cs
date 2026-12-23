using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Contracts.V1.Requests;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Integration;

/// <summary>
/// The operations other modules perform on B5.
/// <para>
/// <b>B5 published the payload and never published the operation.</b> Every vertical that owns
/// uploads already built a frozen <c>AttachMediaRequest</c> — B5's own V1 contract — and then
/// wrapped it in <c>AttachMediaCommand</c>, which is B5's <em>application</em> layer, and
/// dispatched that. Seven modules did it identically, each in a single <c>*MediaClaimer</c>
/// class, and each of their doc comments says the same thing: that the module consumes B5's
/// frozen contract and edits nothing in B5. They were right about the intent. The envelope was
/// the leak. BARCH-001 / BSOLID-003.
/// </para>
/// <para>
/// Everything named here is published: the request and response types are B5's <c>Contracts.V1</c>,
/// and the owner type and role vocabulary are <c>Diaspora.Contracts.Media.V1</c>. A consumer
/// needs no part of B5's Domain or Application to claim an upload.
/// </para>
/// <para>
/// <b>The pipeline is unchanged.</b> The implementation dispatches the same commands through the
/// same sender, so authorisation, validation, auditing and the transaction behave exactly as
/// they did when each vertical dispatched them itself — this moves who constructs the envelope,
/// not what happens to it.
/// </para>
/// </summary>
public interface IMediaAttachments
{
    /// <summary>
    /// Claims an uploaded asset for an owning entity.
    /// <para>
    /// The call every vertical makes after saving its own record. <b>Not optional:</b> B5 sweeps
    /// assets nothing ever attached, so an unclaimed upload is an image that disappears a day
    /// later, silently, because the upload itself succeeded.
    /// </para>
    /// </summary>
    Task<Result<MediaAssetResponse>> AttachAsync(
        AttachMediaRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Claims every upload one row names, in the same save as the row: all of them, or none (23 Dec 2026).
    /// <para>
    /// <b>Call it before the row is saved, and return its refusal.</b> <see cref="AttachAsync"/> saves on its own, so it
    /// can only follow the row's own save, which is too late to refuse the row. This one changes nothing when it refuses
    /// and saves nothing when it does not, so the row and its files are written together.
    /// </para>
    /// <para>
    /// Not through the command pipeline, for that reason. The caller has authorised the member already; whose file it is
    /// is checked here, for the member it is told.
    /// </para>
    /// </summary>
    /// <param name="memberId">Who names them. Each has to be their own upload, or one they were given to manage.</param>
    /// <param name="ownerType">What kind of thing holds them from now on.</param>
    /// <param name="ownerId">Which one.</param>
    /// <param name="files">Each upload, and what it is there, from <see cref="MediaReferenceRoles"/> or the module's own list.</param>
    /// <param name="cancellationToken">The usual.</param>
    Task<Result> ClaimWithRowAsync(
        Guid memberId,
        MediaOwnerType ownerType,
        Guid ownerId,
        IReadOnlyDictionary<Guid, string> files,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lets go of what a row no longer names, in the same save as the row (23 Dec 2026): a logo that was replaced, a
    /// document that was taken off a draft. The sweep that collects uploads nothing has claimed deletes them.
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
    /// Claims an upload as the caller's avatar or cover and makes it publicly addressable.
    /// </summary>
    /// <param name="role">
    /// <c>MediaReferenceRoles.Avatar</c> or <c>MediaReferenceRoles.Cover</c>; any other value is
    /// refused by B5 rather than by the caller.
    /// </param>
    Task<Result<ProfileImageResponse>> PublishProfileImageAsync(
        Guid mediaId, string role, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes a profile image private again once the member no longer shows it. A no-op rather
    /// than a failure when the asset is gone or was never theirs.
    /// </summary>
    Task<Result> WithdrawProfileImageAsync(
        Guid mediaId, string role, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes these assets for good, for an erasure (21 Dec 2026): the stored files at once, and the
    /// rows — variants, grants, the placements and jobs and upload sessions that name them — with the
    /// caller's next save. Deleted assets are found too: a photograph a member deleted still holds its
    /// file, its name and its caption.
    /// <para>
    /// <b>Not through the command pipeline</b>, unlike the three operations above. An erasure runs on the
    /// provider's own scope, often a sweep with no caller to authorise, and its rows must go in the
    /// provider's unit of work rather than in a save of their own. Call it before the rows that held the
    /// assets go, as every erasure provider does its outside effects first; it is safe to call twice.
    /// </para>
    /// </summary>
    /// <returns>How many assets were erased. Zero on a second run.</returns>
    /// <exception cref="InvalidOperationException">
    /// A file lives with a storage provider this host does not have. Nothing was deleted or staged.
    /// </exception>
    Task<int> EraseAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes those of these assets that <paramref name="uploaderId"/> uploaded, the same way as
    /// <see cref="EraseAsync"/>, and leaves the rest (22 Dec 2026).
    /// <para>
    /// <b>For an identifier a row merely holds.</b> A row that keeps a media identifier often keeps what the
    /// client sent, and nothing made sure the file was theirs to name. Erasing by it alone would let a member
    /// write somebody else's file into a row of their own and have their account's erasure delete it.
    /// </para>
    /// </summary>
    /// <returns>How many assets were erased. Zero on a second run.</returns>
    Task<int> EraseUploadedByAsync(
        Guid uploaderId, IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes every asset one owning entity holds, and that owner's collections, the same way as
    /// <see cref="EraseAsync"/> — for the provider deleting the listing, post or guide they belonged to.
    /// </summary>
    /// <param name="ownerType">
    /// What owns them. Never <see cref="MediaOwnerType.Unassigned"/>: unclaimed uploads belong to nobody
    /// yet, and erasing "everything unassigned" would erase every member's unfinished upload.
    /// </param>
    /// <param name="ownerId">The owning entity's identifier.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>How many assets were erased. Zero on a second run.</returns>
    Task<int> EraseForOwnerAsync(
        MediaOwnerType ownerType, Guid ownerId, CancellationToken cancellationToken = default);
}
