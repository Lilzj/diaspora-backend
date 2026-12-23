using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Community.Infrastructure.Content;

/// <summary>
/// Community's content source for comments.
/// <para>
/// Comments are reportable and reactable but <b>not commentable</b> — a reply is a comment on
/// the same content with a parent, not a comment on a comment. <see cref="ContentDescriptor.AcceptsComments"/>
/// is therefore always false here, which is what stops a client accidentally creating a second
/// threading model.
/// </para>
/// </summary>
public sealed class CommentContentSource : ICommunityContentSource
{
    private readonly ICommentRepository _comments;
    private readonly ILeavingMembers _leaving;

    public CommentContentSource(ICommentRepository comments, ILeavingMembers leaving)
    {
        _comments = comments;
        _leaving = leaving;
    }

    public CommunityContentType ContentType => CommunityContentType.Comment;

    public async Task<ContentDescriptor?> DescribeAsync(
        Guid contentId, CancellationToken cancellationToken = default)
    {
        var comment = await _comments.GetAsync(CommentId.From(contentId), cancellationToken);

        return comment is null ? null : Describe(comment, await _leaving.ListAsync(cancellationToken));
    }

    public async Task<IReadOnlyDictionary<Guid, ContentDescriptor>> DescribeManyAsync(
        IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(contentIds);

        var described = new Dictionary<Guid, ContentDescriptor>();
        var leaving = await _leaving.ListAsync(cancellationToken);

        foreach (var id in contentIds.Distinct())
        {
            var comment = await _comments.GetAsync(CommentId.From(id), cancellationToken);

            if (comment is not null)
            {
                described[id] = Describe(comment, leaving);
            }
        }

        return described;
    }

    private static ContentDescriptor Describe(Comment comment, IReadOnlyList<UserId> leaving) => new()
    {
        Reference = comment.Reference,
        AuthorId = comment.AuthorId.Value,
        Title = comment.IsTombstoned ? "(removed comment)" : Summarise(comment.Body.Value),
        Exists = !comment.IsDeleted && !leaving.Contains(comment.AuthorId),
        Visibility = VisibilityLevel.Public,
        AcceptsComments = false
    };

    private static string Summarise(string body) =>
        body.Length <= 120 ? body : body[..117] + "...";
}
