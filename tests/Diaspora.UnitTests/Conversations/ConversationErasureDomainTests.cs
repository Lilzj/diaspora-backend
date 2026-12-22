using Diaspora.Modules.Conversations.Domain.Conversations;
using Diaspora.Modules.Conversations.Domain.Identifiers;
using Diaspora.Modules.Conversations.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Conversations;

/// <summary>
/// What an erasure takes out of a conversation the other side keeps — 21 Dec 2026, PR 4a.
/// <para>
/// The erased member's own handling of it (archive, mute, pin, read and delivery positions, unread
/// count, reminders) and their name and photograph in the context snapshot. Their participant row,
/// their role and when they joined and left stay: that is the other side's record of who they spoke to.
/// </para>
/// </summary>
public sealed class ConversationErasureDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Buyer = UserId.From(Guid.Parse("11111111-1111-1111-1111-111111111111"));
    private static readonly UserId Seller = UserId.From(Guid.Parse("22222222-2222-2222-2222-222222222222"));

    [Fact]
    public void Forgetting_a_participants_state_clears_what_was_only_theirs_and_keeps_the_row()
    {
        var conversation = Open(ConversationTypeKeys.MarketplaceListing, "Seller: Amara Okafor");
        var messageId = ConversationMessageId.New();

        conversation.RecordMessage(messageId, Seller, Now).IsSuccess.Should().BeTrue();
        conversation.MarkRead(Buyer, messageId, Now).IsSuccess.Should().BeTrue();
        conversation.Archive(Buyer, Now).IsSuccess.Should().BeTrue();
        conversation.Mute(Buyer, until: null, Now).IsSuccess.Should().BeTrue();
        conversation.Pin(Buyer, currentPinCount: 0, Now).IsSuccess.Should().BeTrue();
        conversation.NoteUnreadReported(Buyer, Now);

        var before = conversation.ParticipantFor(Buyer)!;
        before.HoldsState.Should().BeTrue();

        conversation.RemoveParticipant(Buyer, Now).IsSuccess.Should().BeTrue();
        conversation.ForgetParticipantState(Buyer, Now).Should().BeTrue();

        var row = conversation.ParticipantFor(Buyer)!;
        row.HoldsState.Should().BeFalse();
        row.IsArchived.Should().BeFalse();
        row.IsMuted.Should().BeFalse();
        row.IsPinned.Should().BeFalse();
        row.LastReadMessageId.Should().BeNull();
        row.LastDeliveredMessageId.Should().BeNull();
        row.UnreadNoticedAt.Should().BeNull();
        row.UnreadCount.Should().Be(0);
        row.LeftAt.Should().Be(Now, "the row stays, marked left");
        row.JoinedAt.Should().Be(Now);

        conversation.ParticipantFor(Seller)!.HoldsState.Should().BeTrue("the other side's state is theirs");
        conversation.ForgetParticipantState(Buyer, Now).Should().BeFalse("a second run finds nothing");
    }

    [Fact]
    public void The_sellers_name_leaves_a_listing_conversation_when_the_seller_is_erased()
    {
        var conversation = Open(ConversationTypeKeys.MarketplaceListing, "Seller: Amara Okafor");

        conversation.ContextNames(Buyer).Should().BeFalse("the subtitle names the seller, not the buyer");
        conversation.RedactContext(Buyer, Now).Should().BeFalse();
        conversation.Context.EntitySubtitle.Should().Be("Seller: Amara Okafor");

        conversation.ContextNames(Seller).Should().BeTrue();
        conversation.RedactContext(Seller, Now).Should().BeTrue();

        conversation.Context.EntitySubtitle.Should().BeNull();
        conversation.Context.EntityTitle.Should().Be("Toyota Corolla 2018", "the listing is not the member");
        conversation.Context.EntityImageMediaId.Should().NotBeNull("the listing's photo is the listing's");

        conversation.RedactContext(Seller, Now).Should().BeFalse("a second run finds nothing");
    }

    [Fact]
    public void A_private_conversation_loses_the_heading_and_photo_its_client_wrote_into_it()
    {
        var conversation = Open(ConversationTypeKeys.PrivateConversation, "Lagos");

        conversation.RedactContext(Seller, Now).Should().BeTrue();

        conversation.Context.EntityTitle.Should().Be(ConversationContext.RedactedPrivateTitle);
        conversation.Context.EntitySubtitle.Should().BeNull();
        conversation.Context.EntityImageMediaId.Should().BeNull("only the reference goes; the file is another module's");
        conversation.Context.EntityId.Should().Be("entity-1");

        conversation.ContextNames(Buyer).Should().BeFalse("nothing is left to take out, for either of them");
        conversation.RedactContext(Seller, Now).Should().BeFalse();
    }

    private static Conversation Open(string type, string subtitle) =>
        Conversation.Open(
            ConversationId.New(),
            ConversationContext.Create(
                ConversationType.From(type),
                "entity-1",
                type == ConversationTypeKeys.PrivateConversation ? "Amara Okafor" : "Toyota Corolla 2018",
                Now,
                subtitle,
                Guid.NewGuid()),
            Buyer,
            Seller,
            Now).Value;
}
