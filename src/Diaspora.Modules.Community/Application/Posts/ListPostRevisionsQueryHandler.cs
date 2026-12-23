using Diaspora.Application.Abstractions;
using Diaspora.Modules.Community.Application.Mapping;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Community.Contracts.V1.Responses;
using Diaspora.Modules.Community.Domain.Errors;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Community.Application.Posts;

/// <summary>Reads a post's revisions, newest first.</summary>
public sealed class ListPostRevisionsQueryHandler
    : IQueryHandler<ListPostRevisionsQuery, IReadOnlyList<PostRevisionResponse>>
{
    private readonly ICommunityPostRepository _posts;
    private readonly ILeavingMembers _leaving;

    public ListPostRevisionsQueryHandler(ICommunityPostRepository posts, ILeavingMembers leaving)
    {
        _posts = posts;
        _leaving = leaving;
    }

    public async Task<Result<IReadOnlyList<PostRevisionResponse>>> Handle(
        ListPostRevisionsQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var post = await _posts.GetAsync(CommunityPostId.From(request.PostId), cancellationToken);

        if (post is null || (await _leaving.ListAsync(cancellationToken)).Hide(post))
        {
            return Result.Failure<IReadOnlyList<PostRevisionResponse>>(
                CommunityErrors.PostNotFound);
        }

        return Result.Success<IReadOnlyList<PostRevisionResponse>>(
            post.Revisions.Select(PostMapper.ToRevision).ToList());
    }
}
