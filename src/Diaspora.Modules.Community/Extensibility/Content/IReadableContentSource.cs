namespace Diaspora.Modules.Community.Extensibility.Content;

/// <summary>
/// A content source that says who may open its pages.
/// <para>
/// What stands under a page, and what people do about it, are part of it (24 Dec 2026). Whoever may open the page may
/// react to it, save it and share it, and reads how many others did. To everybody else each of these answers as it does
/// for something that was never there. Community keeps them, and only the module that keeps the page can say who that
/// is. A <see cref="ContentDescriptor"/> names an audience, and "members" there may be the members of one organization,
/// which nobody here can tell.
/// </para>
/// <para>A kind of content whose source does not implement this can be reported, and nothing else.</para>
/// </summary>
public interface IReadableContentSource : ICommunityContentSource
{
    /// <summary>
    /// Whether the caller may open this item's page. No for one that does not exist.
    /// <para>Ask the rule that the page itself asks, and do not copy it.</para>
    /// </summary>
    Task<bool> CanReadAsync(Guid contentId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether the caller may react to this item, save it and share it. Whoever may open its page, unless the module
    /// says otherwise: a page can also open as the record of something somebody did, for them to read and no more.
    /// </summary>
    Task<bool> CanActOnAsync(Guid contentId, CancellationToken cancellationToken = default) =>
        CanReadAsync(contentId, cancellationToken);
}
