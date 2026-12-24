using Diaspora.Contracts.Media.V1;

namespace Diaspora.Platform.Services.Abstractions;

/// <summary>
/// Says who may open the files that one kind of thing holds (23 Dec 2026).
/// <para>
/// <b>Every upload is private to whoever uploaded it.</b> Media cannot know that a fundraiser was published, or taken
/// down since. So it asks, each time somebody else opens a file, and refuses until the answer is yes.
/// </para>
/// <para>
/// <b>Why the platform declares it.</b> As for <see cref="IFileClaims"/>. A module that may use Media implements its
/// <c>IMediaAccessPolicy</c>; one that may not registers this. Either way one answer speaks for each kind of thing.
/// </para>
/// <para>
/// <b>It only ever lets somebody in.</b> Whoever uploaded a file goes on seeing it, and changing or deleting it stays
/// with them. A file that was deleted or quarantined opens for nobody, whatever this says.
/// </para>
/// </summary>
public interface IFileAudience
{
    /// <summary>The kind of thing this answers for.</summary>
    MediaOwnerType OwnerType { get; }

    /// <summary>
    /// Whether whoever is asking may see one of these things, and so a file it holds.
    /// <para>
    /// The module's own rule for the page and never a second one, so that a picture opens for exactly the people who
    /// can open the page it is on. Asked for every file somebody opens, so it should be a cheap lookup.
    /// </para>
    /// </summary>
    /// <param name="ownerId">The thing that holds the file.</param>
    /// <param name="role">What the file is there. No, for one the page does not show.</param>
    /// <param name="cancellationToken">The usual.</param>
    Task<bool> IncludesCallerAsync(Guid ownerId, string role, CancellationToken cancellationToken = default);
}
