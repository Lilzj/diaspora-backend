using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Community.Integration;

/// <summary>
/// Comments, for a module that owns content but not conversation.
/// <para>
/// A module that has registered a content source can use this to add or read comments on its own
/// items in-process, without going through HTTP and without knowing what a comment row looks
/// like. Everything else about comments — threading, moderation, mentions, tombstoning — comes
/// for free and identically to every other surface.
/// </para>
/// </summary>
public interface ICommunityCommentService
{
    /// <summary>
    /// Adds a comment in the name of the caller, who has to be able to open the page it goes under. To anybody else
    /// the content is not there.
    /// </summary>
    Task<Result<Comment>> AddAsync(
        ContentReference content,
        UserId authorId,
        string body,
        CommentId? parentCommentId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The thread under a piece of content. It does not ask who will read it: a module that shows it to somebody asks
    /// its own page's rule first.
    /// </summary>
    Task<CommentThread> GetThreadAsync(
        ContentReference content,
        int rootLimit,
        bool includeHidden = false,
        CancellationToken cancellationToken = default);

    Task<int> CountAsync(ContentReference content, CancellationToken cancellationToken = default);
}
