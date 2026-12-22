using Diaspora.Contracts.Community.V1;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Enums;
using Diaspora.Modules.Community.Domain.Events;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Community;

/// <summary>
/// The two changes an erasure makes to what stays in Community — 21 Dec 2026, PR 4a.
/// <para>
/// A comment others replied to keeps its place in the thread and loses every word of its author's
/// ("Comment deleted"); and a mention of the erased member in somebody else's post or comment goes back
/// to the plain text that was typed, with no link to them and no copy of their name.
/// </para>
/// </summary>
public sealed class CommunityErasureDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly ContentReference Content =
        ContentReference.Create(CommunityContentType.Post, Guid.NewGuid());

    // ── The placeholder ─────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_comment_others_replied_to_keeps_its_place_and_loses_every_word()
    {
        var author = UserId.New();
        var comment = Comment.Create(Content, author, Body("Ask Amara at 14 Mill Lane."), null, Now).Value;

        comment.AddMention(MentionTarget.Resolved(MentionTargetType.Member, "amara", Guid.NewGuid(), "Amara"), 4, 6);
        comment.AttachMedia(MediaId.From(Guid.NewGuid()));
        comment.Quote(CommentId.New());
        comment.ClearDomainEvents();

        comment.EraseForAuthor(Now).Should().BeTrue();

        comment.Body.Value.Should().Be(Comment.ErasedBody);
        comment.Mentions.Should().BeEmpty();
        comment.AttachmentMediaId.Should().BeNull();
        comment.QuotedCommentId.Should().BeNull();
        comment.Status.Should().Be(CommentStatus.Deleted);
        comment.IsDeleted.Should().BeTrue();
        comment.AuthorId.Should().Be(author, "the identifier stays; it points at the anonymised account");
        comment.IsErasedForAuthor.Should().BeTrue();

        comment.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<CommentRemovedDomainEvent>()
            .Which.ByModerator.Should().BeFalse("it goes as an author's delete does, so Trust reacts the same way");

        comment.ClearDomainEvents();
        comment.EraseForAuthor(Now).Should().BeFalse("a second run finds nothing left to take out");
        comment.DomainEvents.Should().BeEmpty();
    }

    [Fact]
    public void A_comment_its_author_had_already_deleted_is_emptied_without_a_second_removal()
    {
        var comment = Comment.Create(Content, UserId.New(), Body("Deleted, but the words were kept."), null, Now).Value;
        comment.MarkDeleted(Now, null);
        comment.ClearDomainEvents();

        comment.EraseForAuthor(Now.AddDays(30)).Should().BeTrue();

        comment.Body.Value.Should().Be(Comment.ErasedBody, "a deleted comment still held its text until now");
        comment.DeletedAt.Should().Be(Now, "it was deleted when its author deleted it");
        comment.DomainEvents.Should().BeEmpty("the removal was announced when it happened");
    }

    // ── Mentions of the erased member ───────────────────────────────────────────────────────

    [Fact]
    public void A_mention_of_the_erased_member_in_a_post_becomes_the_text_that_was_typed()
    {
        var erased = Guid.NewGuid();
        var other = Guid.NewGuid();

        var post = CommunityPost.Draft(
            UserId.New(),
            PublishingIdentity.Personal(),
            PostBody.Create("Thanks @amara and @kofi for the lift.").Value,
            null,
            PostCategory.Traffic,
            UrgencyLevel.Normal,
            ContentAudience.Public,
            PostLocationContext.None,
            Now).Value;

        post.AddMention(MentionTarget.Resolved(MentionTargetType.Member, "amara", erased, "Amara Okafor"), 7, 6);
        post.AddMention(MentionTarget.Resolved(MentionTargetType.Member, "kofi", other, "Kofi Mensah"), 18, 5);

        post.ForgetMentionOf(erased).Should().Be(1);

        var forgotten = post.Mentions.Single(mention => mention.Target.Handle == "amara");
        forgotten.Target.Type.Should().Be(MentionTargetType.Unresolved);
        forgotten.Target.TargetId.Should().BeNull();
        forgotten.Target.DisplayName.Should().BeNull("no copy of their name is left");
        forgotten.StartOffset.Should().Be(7, "it still renders where it was typed");

        var kept = post.Mentions.Single(mention => mention.Target.Handle == "kofi");
        kept.Target.TargetId.Should().Be(other, "somebody else's mention is theirs");
        kept.Target.DisplayName.Should().Be("Kofi Mensah");

        post.Body.Value.Should().Be("Thanks @amara and @kofi for the lift.", "the body is the author's text");
        post.IsEdited.Should().BeFalse("nobody edited the post");
        post.ForgetMentionOf(erased).Should().Be(0, "a second run finds nothing");
    }

    [Fact]
    public void A_mention_of_the_erased_member_in_a_comment_becomes_the_text_that_was_typed()
    {
        var erased = Guid.NewGuid();
        var organisation = Guid.NewGuid();

        var comment = Comment.Create(Content, UserId.New(), Body("@amara see @diaspora-ng"), null, Now).Value;
        comment.AddMention(MentionTarget.Resolved(MentionTargetType.Member, "amara", erased, "Amara Okafor"), 0, 6);

        // An organisation that happens to share the identifier is not a member, and is not forgotten.
        comment.AddMention(MentionTarget.Resolved(MentionTargetType.Organization, "diaspora-ng", erased, "Diaspora NG"), 11, 12);
        comment.AddMention(MentionTarget.Resolved(MentionTargetType.Organization, "other", organisation, "Other"), 0, 0);

        comment.ForgetMentionOf(erased).Should().Be(1);

        comment.Mentions.Count(mention => mention.Target.Type == MentionTargetType.Unresolved).Should().Be(1);
        comment.Mentions.Single(mention => mention.Target.Handle == "amara").Target.DisplayName.Should().BeNull();
        comment.Mentions.Single(mention => mention.Target.Handle == "diaspora-ng").Target.TargetId.Should().Be(erased);
        comment.IsEdited.Should().BeFalse();
        comment.ForgetMentionOf(erased).Should().Be(0);
    }

    private static CommentBody Body(string value) => CommentBody.Create(value).Value;
}
