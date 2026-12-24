using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Whoever may read a comment, and what it is about, sees the picture on it.
/// <para>
/// This module knows who may read a post. Of what another module holds it knows only the audience that module declares,
/// and there "members" may be the members of one organization, which nobody here can tell. So under anything but a post
/// the picture opens where the content is public, and otherwise stays with whoever uploaded it.
/// </para>
/// </summary>
public sealed class CommentMediaPolicy : PageMediaPolicy
{
    private readonly ICommentRepository _comments;
    private readonly ICommunityPostReader _posts;
    private readonly CommunityContentSourceRegistry _sources;
    private readonly VisibilityService _visibility;
    private readonly ICurrentUser _currentUser;
    private readonly ILeavingMembers _leaving;

    public CommentMediaPolicy(
        ICommentRepository comments,
        ICommunityPostReader posts,
        CommunityContentSourceRegistry sources,
        VisibilityService visibility,
        ICurrentUser currentUser,
        ILeavingMembers leaving)
    {
        _comments = comments;
        _posts = posts;
        _sources = sources;
        _visibility = visibility;
        _currentUser = currentUser;
        _leaving = leaving;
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

        return comment is { IsReadableByOthers: true }
            && comment.AttachmentMediaId?.Value == request.MediaId.Value
            && !await _leaving.IncludesAsync(comment.AuthorId, cancellationToken)
            && await IsOpenAsync(comment.Content, cancellationToken);
    }

    private async Task<bool> IsOpenAsync(ContentReference content, CancellationToken cancellationToken)
    {
        if (content.Type != CommunityContentType.Post)
        {
            return await _sources.DescribeAsync(content, cancellationToken)
                is { Exists: true, Visibility: VisibilityLevel.Public };
        }

        var post = await _posts.GetUntrackedAsync(CommunityPostId.From(content.Id), cancellationToken);

        return post is not null
            && (await _visibility.RequirePostReadAsync(post, cancellationToken)).IsSuccess;
    }
}
