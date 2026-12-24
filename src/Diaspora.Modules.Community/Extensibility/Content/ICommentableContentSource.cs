namespace Diaspora.Modules.Community.Extensibility.Content;

/// <summary>
/// A content source whose pages take comments.
/// <para>
/// The comments under a page are part of it (24 Dec 2026): whoever may open the page reads them and may add one, and
/// nobody else. Community keeps the comments, and only the module that keeps the page can say who that is. A
/// <see cref="ContentDescriptor"/> names an audience, and "members" there may be the members of one organization,
/// which nobody here can tell.
/// </para>
/// <para>A kind of content whose source does not implement this takes no comments, whatever it says of itself.</para>
/// </summary>
public interface ICommentableContentSource : ICommunityContentSource
{
    /// <summary>
    /// Whether the caller may open this item's page. No for one that does not exist.
    /// <para>Ask the rule that the page itself asks, and do not copy it.</para>
    /// </summary>
    Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default);
}
