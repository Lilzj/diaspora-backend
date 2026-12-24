using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Whoever may read a post sees what is on it: its files, the picture of a link in it, and those of its poll.
/// </summary>
public sealed class CommunityPostMediaPolicy : PageMediaPolicy
{
    private readonly ICommunityPostReader _posts;
    private readonly VisibilityService _visibility;
    private readonly ICurrentUser _currentUser;

    public CommunityPostMediaPolicy(
        ICommunityPostReader posts, VisibilityService visibility, ICurrentUser currentUser)
    {
        _posts = posts;
        _visibility = visibility;
        _currentUser = currentUser;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.CommunityUpdate;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The page asks for this before it asks anything about the post, so nobody reads one without an account.
        if (!_currentUser.Permissions.Contains(CommunityPermissions.Read, StringComparer.Ordinal))
        {
            return false;
        }

        var post = await _posts.GetUntrackedAsync(CommunityPostId.From(request.OwnerId), cancellationToken);

        return post is not null
            && Shows(post, request.MediaId.Value)
            && (await _visibility.RequirePostReadAsync(post, cancellationToken)).IsSuccess;
    }

    private static bool Shows(CommunityPost post, Guid mediaId) =>
        post.Attachments.Any(file => file.MediaId?.Value == mediaId || file.LinkImageMediaId == mediaId)
        || post.Poll?.Options.Any(option => option.ImageMediaId?.Value == mediaId) == true;
}
