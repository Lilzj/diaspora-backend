using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Application.Mapping;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Community.Contracts.V1.Responses;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Policies;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Modules.Community.Integration;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Community.Application.Comments;

/// <summary>
/// Reads a thread.
/// <para>
/// No query per root: a page of top-level comments, then everything beneath that page, at every
/// level, in one batch. A thread of two hundred comments takes as many round trips as one of
/// three, and the shape does not change as it grows.
/// </para>
/// <para>
/// The comments under a page are part of it (24 Dec 2026). To somebody who may not open the page the thread says
/// what it says under something that was never there, also when they wrote in it themselves.
/// </para>
/// </summary>
public sealed class GetCommentThreadQueryHandler
    : IQueryHandler<GetCommentThreadQuery, CommentThreadResponse>
{
    private readonly ICommentRepository _comments;
    private readonly ContentReferenceResolver _references;
    private readonly ICommunitySocialService _social;
    private readonly ViewerContextResolver _viewers;
    private readonly CommunityAuthorNames _authorNames;
    private readonly ICurrentUser _currentUser;
    private readonly ILeavingMembers _leaving;

    public GetCommentThreadQueryHandler(
        ICommentRepository comments,
        ContentReferenceResolver references,
        ICommunitySocialService social,
        ViewerContextResolver viewers,
        CommunityAuthorNames authorNames,
        ICurrentUser currentUser,
        ILeavingMembers leaving)
    {
        _comments = comments;
        _references = references;
        _social = social;
        _viewers = viewers;
        _authorNames = authorNames;
        _currentUser = currentUser;
        _leaving = leaving;
    }

    public async Task<Result<CommentThreadResponse>> Handle(
        GetCommentThreadQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var reference = _references.Resolve(request.ContentType, request.ContentId);

        if (reference.IsFailure)
        {
            return Result.Failure<CommentThreadResponse>(reference.Error);
        }

        // Nothing of this kind takes comments, so there is nothing to look for.
        if (!_references.TakesComments(reference.Value.Type))
        {
            return Result.Success(Empty(reference.Value, commentsClosed: true));
        }

        // Staff deciding a case read a thread under a page they may not open.
        if (!_currentUser.Permissions.Contains(CommunityPermissions.ModerationRead, StringComparer.Ordinal)
            && !await _references.CanReadAsync(reference.Value, cancellationToken))
        {
            return Result.Success(Empty(reference.Value, commentsClosed: false));
        }

        var leaving = await _leaving.ListAsync(cancellationToken);
        var descriptor = await _references.DescribeAsync(reference.Value, cancellationToken);
        var viewer = await _viewers.ResolveAsync(cancellationToken);

        var roots = await _comments.ListRootsAsync(
            reference.Value,
            FeedCursor.Decode(request.Cursor),
            Math.Clamp(request.Limit, 1, CommunityLimits.MaxFeedPageSize),
            includeHidden: false,
            cancellationToken);

        var replies = roots.Items.Count == 0
            ? []
            : await _comments.ListRepliesAsync(
                reference.Value,
                roots.Items.Select(comment => comment.Id).ToList(),
                CommunityLimits.MaxRepliesPerRootComment,
                includeHidden: false,
                cancellationToken);

        var all = new List<Comment>(roots.Items);
        all.AddRange(replies);

        var thread = CommentThread.Assemble(reference.Value, all);

        var social = await _social.GetSummariesAsync(
            all.Select(comment => comment.Reference).ToList(), viewer.UserId, cancellationToken);

        // Every author on the page, replies included, in one lookup.
        var names = await _authorNames.ResolveAsync(
            all.Select(comment => comment.AuthorId), cancellationToken);

        var repliesLeftOut = await _comments.CountRepliesLeftOutAsync(
            all.Select(comment => comment.Id).ToList(), cancellationToken);

        return Result.Success(new CommentThreadResponse
        {
            ContentType = CommunityWireNames.ToWire(reference.Value.Type),
            ContentId = reference.Value.Id,
            Comments = thread.Roots
                .Select(node => CommentMapper.ToResponse(node, viewer, social, names, leaving, repliesLeftOut))
                .ToList(),
            TotalCount = await _comments.CountAsync(reference.Value, cancellationToken),
            NextCursor = roots.NextCursor,
            HasMore = roots.HasMore,
            CommentsClosed = descriptor is not null && !descriptor.AcceptsComments
        });
    }

    private static CommentThreadResponse Empty(ContentReference content, bool commentsClosed) => new()
    {
        ContentType = CommunityWireNames.ToWire(content.Type),
        ContentId = content.Id,
        Comments = [],
        TotalCount = 0,
        NextCursor = null,
        HasMore = false,
        CommentsClosed = commentsClosed
    };
}
