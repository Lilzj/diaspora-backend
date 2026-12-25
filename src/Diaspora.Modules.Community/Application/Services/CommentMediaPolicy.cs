using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Whoever may open a page sees the pictures in the comments under it, as long as the thread shows the comment.
/// </summary>
public sealed class CommentMediaPolicy : PageMediaPolicy
{
    private readonly ICommentRepository _comments;
    private readonly ContentReferenceResolver _references;
    private readonly ICurrentUser _currentUser;

    public CommentMediaPolicy(
        ICommentRepository comments, ContentReferenceResolver references, ICurrentUser currentUser)
    {
        _comments = comments;
        _references = references;
        _currentUser = currentUser;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.Comment;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // As for a post: a thread is for those with an account.
        if (!_currentUser.Permissions.Contains(CommunityPermissions.Read, StringComparer.Ordinal))
        {
            return false;
        }

        var comment = await _comments.GetUntrackedAsync(CommentId.From(request.OwnerId), cancellationToken);

        return comment is not null
            && comment.AttachmentMediaId?.Value == request.MediaId.Value
            && await _references.CanReadAsync(comment, cancellationToken);
    }
}
