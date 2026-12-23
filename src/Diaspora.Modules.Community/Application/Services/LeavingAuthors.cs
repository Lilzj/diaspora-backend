using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Whether a post in hand is out of sight because its author waits for their account to be deleted
/// (23 Dec 2026). The feeds and the counts leave the same posts out in their query.
/// </summary>
internal static class LeavingAuthors
{
    /// <summary>
    /// A post they wrote as themselves goes with them. One they wrote for an organisation stays, as the erasure
    /// leaves it.
    /// </summary>
    public static bool Hide(this IReadOnlyList<UserId> leaving, CommunityPost post) =>
        post.Publisher.IsPersonal && leaving.Contains(post.AuthorId);
}
