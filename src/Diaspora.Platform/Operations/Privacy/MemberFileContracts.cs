namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// Deletes files one member uploaded, by the references another module kept to them, for that member's erasure
/// (23 Dec 2026).
/// <para>
/// <b>Why the platform declares it.</b> A module that may use Media asks its attachments port. Trust may not: it
/// comes before Media in the order modules build on each other. What Trust holds about an identity document or a
/// selfie is a reference, the one <c>IStorageService</c> reads it by. That service deletes stored bytes and nothing
/// that records them, and does not ask whose file it is, so an erasure needs more than it offers.
/// </para>
/// <para>
/// <b>A host may have none.</b> A caller takes them as a list, as it takes storage services. One that holds
/// references and is given nobody to delete the files fails, and says so on the receipt: a row removed before its
/// file leaves a file that nothing will ever look for again.
/// </para>
/// </summary>
public interface IMemberFileEraser
{
    /// <summary>
    /// Deletes the stored files at once, and whatever is recorded about them with the caller's next save.
    /// <para>
    /// <b>Only what this member uploaded, and only what their own erasure takes.</b> A reference is what a client
    /// sent, so somebody else's file is left where it is, and so is one that also serves something other people keep,
    /// such as the logo of an organisation or a photograph in a conversation. A reference that no longer leads
    /// anywhere is passed over, which is what makes this safe to call twice.
    /// </para>
    /// <para>
    /// <b>A file nothing records says nothing about whose it is.</b> One written through <c>IStorageService</c>
    /// itself has a name and no row. The caller leaves out any that somebody else's record names as well.
    /// </para>
    /// </summary>
    /// <param name="uploaderId">The member whose erasure it is.</param>
    /// <param name="references">What <c>IStorageService</c> would be asked to read each file by.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>How many files were deleted. Never more than were named, and zero on a second run.</returns>
    /// <exception cref="InvalidOperationException">
    /// A file lives with a storage provider this host does not have. Nothing was deleted or staged.
    /// </exception>
    Task<int> EraseUploadedByAsync(
        Guid uploaderId, IReadOnlyCollection<string> references, CancellationToken cancellationToken = default);
}
