namespace Diaspora.Modules.Community.Extensibility.Content;

/// <summary>
/// A content source whose pages take comments. Whoever may open one reads them and may add one, and nobody else.
/// <para>A kind of content whose source does not implement this takes no comments, whatever it says of itself.</para>
/// </summary>
public interface ICommentableContentSource : IReadableContentSource;
