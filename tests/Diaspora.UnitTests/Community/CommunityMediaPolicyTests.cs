using Diaspora.Contracts.Community.V1;
using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Community;
using Diaspora.Modules.Community.Application.Services;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Follows;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.Modules.Community.Domain.Visibility;
using Diaspora.Modules.Community.Extensibility.Content;
using Diaspora.Modules.Community.Extensibility.Visibility;
using Diaspora.Modules.Location.Integration;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Community;

/// <summary>
/// What is on a post, and what a comment is about (23 Dec 2026). Whom a post opens for is asked over HTTP, in
/// <c>PagePicturesTests</c>.
/// </summary>
public sealed class CommunityMediaPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    private readonly Guid _file = Guid.NewGuid();
    private readonly ICurrentUser _reader = Substitute.For<ICurrentUser>();
    private readonly FakeLeavingMembers _leaving = new();

    public CommunityMediaPolicyTests()
    {
        _reader.UserId.Returns(UserId.New());
        _reader.Permissions.Returns([CommunityPermissions.Read]);
    }

    [Fact]
    public async Task The_picture_of_a_link_opens_with_the_post_it_is_in()
    {
        var post = PostWithLink();

        (await OpensAsync(post, _file)).Should().BeTrue();
        (await OpensAsync(post, Guid.NewGuid())).Should().BeFalse("the post does not show that one");
    }

    /// <summary>Whatever the reason: the policy has none of its own.</summary>
    [Fact]
    public async Task It_stays_closed_for_whoever_the_post_is_closed_to()
    {
        (await OpensAsync(PostWithLink(), _file, new Refusal())).Should().BeFalse();
    }

    /// <summary>
    /// "Members" may be those of one organization, and only the module that holds the content can tell who they are.
    /// </summary>
    [Theory]
    [InlineData(VisibilityLevel.Public, true, true)]
    [InlineData(VisibilityLevel.Public, false, false)]
    [InlineData(VisibilityLevel.Members, true, false)]
    [InlineData(VisibilityLevel.Private, true, false)]
    public async Task Under_what_another_module_holds_a_picture_opens_where_that_is_public(
        VisibilityLevel audience, bool isThere, bool opens)
    {
        var supper = ContentReference.Create(CommunityContentType.Event, Guid.NewGuid());
        var events = Substitute.For<ICommunityContentSource>();
        events.ContentType.Returns(CommunityContentType.Event);
        events.DescribeAsync(supper.Id, Arg.Any<CancellationToken>()).Returns(new ContentDescriptor
        {
            Reference = supper,
            AuthorId = Guid.NewGuid(),
            Title = "Supper club",
            Exists = isThere,
            Visibility = audience
        });

        (await OpensAsync(CommentOn(supper), events)).Should().Be(opens);
    }

    [Fact]
    public async Task Under_what_nobody_can_describe_it_stays_closed()
    {
        var gone = ContentReference.Create(CommunityContentType.Event, Guid.NewGuid());

        (await OpensAsync(CommentOn(gone))).Should().BeFalse();
    }

    [Fact]
    public async Task On_a_comment_it_is_hidden_with_whoever_wrote_it()
    {
        var post = PostWithLink();
        var comment = CommentOn(post.Reference);

        (await OpensAsync(comment, post, _file)).Should().BeTrue();
        (await OpensAsync(comment, post, Guid.NewGuid())).Should().BeFalse("the comment does not show that one");

        _leaving.Leave(comment.AuthorId);
        (await OpensAsync(comment, post, _file)).Should().BeFalse("the post is still open, and its author stays");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    private CommunityPost PostWithLink()
    {
        var post = CommunityPost.Draft(
            UserId.New(),
            PublishingIdentity.Personal(),
            PostBody.Create("The market is open until six.").Value,
            null,
            PostCategory.Traffic,
            UrgencyLevel.Normal,
            ContentAudience.Public,
            PostLocationContext.None,
            Now).Value;

        post.Attach(CommunityAttachment.ForLink(
            LinkPreview.Unfurled("https://example.org/market", "The market", null, null, _file), position: 0))
            .IsSuccess.Should().BeTrue();
        post.Publish(Now).IsSuccess.Should().BeTrue();

        return post;
    }

    private Comment CommentOn(ContentReference content)
    {
        var comment = Comment.Create(
            content, UserId.New(), CommentBody.Create("This is what it looks like now.").Value, parent: null, Now).Value;

        comment.AttachMedia(MediaId.From(_file));

        return comment;
    }

    private Task<bool> OpensAsync(CommunityPost post, Guid file, params IVisibilityEvaluator[] more) =>
        OpensAsync(
            new CommunityPostMediaPolicy(Posts(post), Visibility(more), _reader), post.Id.Value, file);

    private Task<bool> OpensAsync(Comment comment, params ICommunityContentSource[] sources) =>
        OpensAsync(comment, Posts(null), sources, _file);

    private Task<bool> OpensAsync(Comment comment, CommunityPost post, Guid file) =>
        OpensAsync(comment, Posts(post), [], file);

    private Task<bool> OpensAsync(
        Comment comment, ICommunityPostReader posts, IReadOnlyList<ICommunityContentSource> sources, Guid file)
    {
        var comments = Substitute.For<ICommentRepository>();
        comments.GetUntrackedAsync(comment.Id, Arg.Any<CancellationToken>()).Returns(comment);

        return OpensAsync(
            new CommentMediaPolicy(
                comments, posts, new CommunityContentSourceRegistry(sources), Visibility(), _reader, _leaving),
            comment.Id.Value,
            file);
    }

    private static async Task<bool> OpensAsync(PageMediaPolicy policy, Guid page, Guid file) =>
        (await policy.EvaluateAsync(new MediaAccessRequest
        {
            Caller = UserId.New(),
            MediaId = MediaId.From(file),
            OwnerType = policy.OwnerType,
            OwnerId = page,
            Role = MediaReferenceRoles.Attachment,
            RequestedLevel = MediaAccessLevel.Read,
            UploadedBy = UserId.New()
        })).Allowed is true;

    private static ICommunityPostReader Posts(CommunityPost? post)
    {
        var posts = Substitute.For<ICommunityPostReader>();
        posts.GetUntrackedAsync(Arg.Any<CommunityPostId>(), Arg.Any<CancellationToken>()).Returns(post);

        return posts;
    }

    private VisibilityService Visibility(params IVisibilityEvaluator[] more) => new(
        new VisibilityEvaluatorRegistry([new AudienceVisibilityEvaluator(), .. more]),
        new ViewerContextResolver(
            _reader,
            Substitute.For<ITrustService>(),
            Substitute.For<IResidencyDirectory>(),
            Substitute.For<IFollowRepository>(),
            Substitute.For<IGeographicScopeResolver>(),
            NullLogger<ViewerContextResolver>.Instance),
        Substitute.For<IVisibilityRuleRepository>(),
        Substitute.For<ILocationDirectory>(),
        _reader,
        _leaving);

    /// <summary>A reason to refuse a reader that this module does not have yet: the author blocked them.</summary>
    private sealed class Refusal : IVisibilityEvaluator
    {
        public VisibilityDecision Evaluate(VisibilityRequest request) => VisibilityDecision.Deny("blocked");
    }
}
