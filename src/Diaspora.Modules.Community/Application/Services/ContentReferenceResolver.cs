using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Errors;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Community.Application.Services;

/// <summary>
/// Turns a wire content type and identifier into a reference, and checks somebody owns it.
/// <para>
/// The gate every social write passes through. Accepting a comment on a content type no module
/// has claimed produces a row that can never be rendered, moderated or notified about — so an
/// unclaimed type is refused rather than stored, and the refusal names the type.
/// </para>
/// <para>
/// Community's own two types are answered without consulting the registry, because Community is
/// the module that owns them and a self-lookup through a scoped registry on every comment is
/// waste.
/// </para>
/// </summary>
public sealed class ContentReferenceResolver
{
    private readonly CommunityContentSourceRegistry _sources;
    private readonly ICommunityPostReader _posts;
    private readonly VisibilityService _visibility;
    private readonly ILeavingMembers _leaving;

    public ContentReferenceResolver(
        CommunityContentSourceRegistry sources,
        ICommunityPostReader posts,
        VisibilityService visibility,
        ILeavingMembers leaving)
    {
        _sources = sources;
        _posts = posts;
        _visibility = visibility;
        _leaving = leaving;
    }

    /// <summary>Parses and validates. Fails when nothing owns the type.</summary>
    public Result<ContentReference> Resolve(string? contentType, Guid contentId)
    {
        var parsed = CommunityWireNames.ParseContentType(contentType);

        if (parsed.IsFailure)
        {
            return Result.Failure<ContentReference>(parsed.Error);
        }

        if (contentId == Guid.Empty)
        {
            return Result.Failure<ContentReference>(CommunityErrors.ContentNotFound);
        }

        return IsSupported(parsed.Value)
            ? Result.Success(ContentReference.Create(parsed.Value, contentId))
            : Result.Failure<ContentReference>(CommunityErrors.ContentTypeUnsupported);
    }

    public bool IsSupported(CommunityContentType type) =>
        type is CommunityContentType.Post or CommunityContentType.Comment
        || _sources.Find(type) is not null;

    public IReadOnlyList<CommunityContentType> SupportedTypes =>
        new[] { CommunityContentType.Post, CommunityContentType.Comment }
            .Concat(_sources.ClaimedTypes)
            .Distinct()
            .OrderBy(type => (int)type)
            .ToList();

    /// <summary>Whether things of this kind take comments. One of them may still be closed to new ones.</summary>
    public bool TakesComments(CommunityContentType type) =>
        type == CommunityContentType.Post || _sources.Find(type) is ICommentableContentSource;

    /// <summary>
    /// Whether the caller may open the page this refers to, by the rule the page itself asks. The comments under it
    /// and the pictures in them ask this. No for what does not exist, and for what takes no comments.
    /// </summary>
    public async Task<bool> CanReadAsync(
        ContentReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);

        if (reference.Type != CommunityContentType.Post)
        {
            return _sources.Find(reference.Type) is ICommentableContentSource source
                && await source.CanReadAsync(reference.Id, cancellationToken);
        }

        var post = await _posts.GetUntrackedAsync(CommunityPostId.From(reference.Id), cancellationToken);

        return post is not null
            && (await _visibility.RequirePostReadAsync(post, cancellationToken)).IsSuccess;
    }

    /// <summary>
    /// Describes a reference, using Community's own data for its own types and the owning
    /// module's content source for everything else.
    /// </summary>
    public async Task<ContentDescriptor?> DescribeAsync(
        ContentReference reference, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);

        if (reference.Type != CommunityContentType.Post)
        {
            return await _sources.DescribeAsync(reference, cancellationToken);
        }

        var post = await _posts.GetForReadAsync(
            CommunityPostId.From(reference.Id), cancellationToken);

        return post is null
            ? null
            : new ContentDescriptor
            {
                Reference = reference,
                AuthorId = post.AuthorId.Value,
                Title = post.Title ?? post.Body.Value,

                // Nobody can open one whose author waits for their account to be deleted (23 Dec 2026), so nobody
                // comments on it, reacts to it, saves it or shares it.
                Exists = !post.IsDeleted && !(await _leaving.ListAsync(cancellationToken)).Hide(post),
                Visibility = post.Audience.Level,
                CountryCode = post.Location.CountryCode,
                AreaId = post.Location.AreaId,
                AcceptsComments = !post.CommentsClosed
            };
    }
}
