using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Conversations.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Conversations.Domain.Blocks;
using Diaspora.Modules.Conversations.Domain.Conversations;
using Diaspora.Modules.Conversations.Domain.Enums;
using Diaspora.Modules.Conversations.Domain.Identifiers;
using Diaspora.Modules.Conversations.Domain.Messages;
using Diaspora.Modules.Conversations.Domain.ValueObjects;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach Conversations — 21 Dec 2026, PR 4a (owner's decisions 4 and
/// Q14).
/// <para>
/// The other person keeps the conversation and every message in it, the member shown as "Deleted
/// member"; the member leaves, their own settings in it are cleared, and a conversation left with fewer
/// than two people is closed with the others told. A conversation nobody else is still in goes, with
/// its messages and their files. The member's blocks go; blocks against them stay. The download holds
/// both sides of every conversation with <c>fromYou</c> and names, never another member's identifier.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class ConversationsPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Conversations";
    private const string Root = "/api/v1/conversations";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public ConversationsPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task The_other_person_keeps_every_message_from_a_deleted_member_in_a_closed_conversation()
    {
        var world = await SeedAsync();
        var member = world.Member;

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("conversations").Should().Be((ErasureOutcome.Anonymized, 3),
            "the listing they sold, the request they sent, and the group conversation they leave");
        preview.Outcome("conversations nobody else was still in").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("messages in conversations nobody else was still in").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("messages you sent").Should().Be((ErasureOutcome.Retained, 3));
        preview.Outcome("support and appeal conversations").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("members you blocked").Should().Be((ErasureOutcome.Deleted, 1));

        var erased = await Factory.EraseModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(erased);

        await Factory.EraseAccountAsync(member.Id);

        // The other person still reads both sides, the member shown as a deleted member.
        var thread = (await ReadAsync(world.Other.Client, $"{Root}/{world.Listing.Value}")).GetProperty("conversation");
        thread.GetProperty("state").GetString().Should().Be("Closed", "a one-to-one conversation is closed");

        var them = thread.GetProperty("participants").EnumerateArray()
            .Single(participant => participant.GetProperty("userId").GetGuid() == member.Id);
        them.GetProperty("displayName").GetString().Should().Be("Deleted member");

        thread.GetProperty("context").GetProperty("entitySubtitle").ValueKind.Should().Be(JsonValueKind.Null,
            "the seller's name came out of the snapshot");
        thread.GetProperty("context").GetProperty("entityTitle").GetString().Should().Be("Toyota Corolla 2018");

        var texts = (await ReadAsync(world.Other.Client, $"{Root}/{world.Listing.Value}/messages"))
            .GetProperty("items").EnumerateArray()
            .Select(message => message.GetProperty("text").GetString())
            .ToList();
        texts.Should().Contain(["Is it still available?", "Yes, come on Saturday."]);

        (await world.Other.Client.PostAsJsonAsync($"{Root}/{world.Listing.Value}/messages",
                new { text = "Hello?" }, JsonOptions))
            .IsSuccessStatusCode.Should().BeFalse("a closed conversation takes no new messages");

        // The member's side is cleared and marked left; the other side is untouched.
        var listing = await ConversationAsync(world.Listing);
        var row = listing.ParticipantFor(UserId.From(member.Id))!;
        row.LeftAt.Should().NotBeNull();
        row.HoldsState.Should().BeFalse("archive, mute, pin, read position and unread count are gone");
        listing.ParticipantFor(UserId.From(world.Other.Id))!.Should().BeEquivalentTo(world.OtherSide,
            options => options.ComparingByMembers<ConversationParticipant>()
                .Excluding(participant => participant.LastActivityAt));

        // A request the member sent and nobody answered stays for its recipient, closed, nameless.
        var request = await ConversationAsync(world.Request);
        request.Status.Should().Be(ConversationStatus.Closed);
        request.Context.EntityTitle.Should().Be(ConversationContext.RedactedPrivateTitle);
        request.Context.EntityImageMediaId.Should().BeNull();
        request.ParticipantFor(UserId.From(world.Other.Id))!.IsActive.Should().BeTrue();

        // A group conversation with two people left in it stays open.
        var group = await ConversationAsync(world.Group);
        group.Status.Should().Be(ConversationStatus.Active);
        group.ActiveParticipants.Should().HaveCount(2);

        // The conversation nobody else was in is gone, with its messages and the photo in one of them.
        (await Factory.ReadAsync(db => db.Set<Conversation>().IgnoreQueryFilters()
            .CountAsync(conversation => conversation.Id == world.Abandoned))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<ConversationMessage>().IgnoreQueryFilters()
            .CountAsync(message => message.ConversationId == world.Abandoned))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters()
            .CountAsync(asset => asset.Id == MediaId.From(world.Photo)))).Should().Be(0,
            "the photo's stored file and row went before the message did");

        // The support conversation is kept as it was.
        var support = await ConversationAsync(world.Support);
        support.ParticipantFor(UserId.From(member.Id))!.IsActive.Should().BeTrue();

        // The member's block is gone; a block against them stays.
        (await Factory.ReadAsync(db => db.Set<ConversationBlock>()
            .CountAsync(block => block.BlockerUserId == UserId.From(member.Id)))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<ConversationBlock>()
            .CountAsync(block => block.BlockedUserId == UserId.From(member.Id)))).Should().Be(1);

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);
    }

    [Fact]
    public async Task A_second_erasure_reports_only_the_messages_and_support_conversations_that_stay()
    {
        var world = await SeedAsync();

        var first = await Factory.EraseModuleAsync(Module, world.Member.Id);
        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        string[] kept = ["messages you sent", "support and appeal conversations"];

        again.Where(result => !kept.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Where(result => kept.Contains(result.DataSet)).Should().Equal(
            first.Where(result => kept.Contains(result.DataSet)),
            "what stays is still held, and reported the same on every run");

        var (_, auth) = await RegisterAndVerifyAsync();
        (await Factory.EraseModuleAsync(Module, auth.User.Id)).ShouldHoldNothing();
    }

    [Fact]
    public async Task Export_holds_both_sides_with_fromYou_and_names_and_no_other_members_identifier()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        sections.Records("conversations").Should().HaveCount(6, "every conversation they were ever in, the support one included");

        var messages = sections.Records("messages");
        var listing = messages.Where(message => (Guid)message["conversationId"]! == world.Listing.Value).ToList();

        listing.Should().HaveCount(2);
        listing.Should().ContainSingle(message => (bool)message["fromYou"]! && message["from"] == null
            && (string?)message["text"] == "Yes, come on Saturday.");
        listing.Should().ContainSingle(message => !(bool)message["fromYou"]! && (string?)message["from"] == "Amara Okafor"
            && (string?)message["text"] == "Is it still available?");

        messages.Should().NotContain(message => (string?)message["text"] == "Said after you left.",
            "the download stops where the member left");

        sections.Records("members you blocked").Should().ContainSingle()
            .Which["member"].Should().Be("Amara Okafor", "a blocked member is named, not identified");

        var withheld = sections.Should().ContainSingle(section => section.DataSet == "members who blocked you").Subject;
        withheld.Records.Should().BeEmpty();
        withheld.WithheldReason.Should().NotBeNullOrWhiteSpace();

        var values = sections.AllValues();
        foreach (var other in new[] { world.Other.Id, world.Blocked.Id, world.Blocker.Id, world.Third.Id })
        {
            values.Should().NotContain(value => value.Contains(other.ToString(), StringComparison.OrdinalIgnoreCase),
                "never another member's user identifier");
        }

        sections.AllKeys().Should().NotContain(["userId", "senderId", "blockedUserId", "recipientId"]);

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The erasure's own events — the member leaving, conversations closing — delivered through the
    /// outbox tell the other people and nobody writes anything for the member.
    /// </summary>
    [Fact]
    public async Task The_closure_reaches_the_other_person_and_nothing_is_written_for_the_member()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        await Factory.DrainOutboxAsync();
        var before = await NotificationsAsync(world.Member.Id);

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        var listing = world.Listing.Value.ToString();

        var closed = (await Factory.PendingOutboxAsync(typeof(ConversationClosedIntegrationEvent).FullName, limit: 500))
            .Where(message => message.Payload.Contains(listing, StringComparison.OrdinalIgnoreCase))
            .ToList();

        closed.Should().ContainSingle();
        closed[0].Payload.Should().Contain(world.Other.Id.ToString())
            .And.NotContain(world.Member.Id.ToString(), "the member left before it closed, so only the other person is told");

        (await Factory.PendingOutboxAsync(typeof(ConversationParticipantRemovedIntegrationEvent).FullName, limit: 500))
            .Should().Contain(message => message.Payload.Contains(world.Member.Id.ToString(), StringComparison.OrdinalIgnoreCase));

        await Factory.EraseAccountAsync(world.Member.Id);
        await Factory.DrainOutboxAsync();

        (await NotificationsAsync(world.Member.Id)).Should().Be(before, "nothing is written for a member who has gone");

        (await Factory.ReadAsync(db => db.Set<Conversation>().IgnoreQueryFilters().AsNoTracking()
                .Where(conversation => conversation.Participants.Any(participant =>
                    participant.UserId == member && participant.LeftAt == null))
                .Select(conversation => conversation.Id)
                .ToListAsync()))
            .Should().Equal([world.Support], "they are in nothing new, and only the support conversation keeps them");
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Member(Guid Id, HttpClient Client);

    private sealed record World(
        Member Member,
        Member Other,
        Member Third,
        Member Blocked,
        Member Blocker,
        ConversationId Listing,
        ConversationId Request,
        ConversationId Group,
        ConversationId Abandoned,
        ConversationId Support,
        Guid Photo,
        ConversationParticipant OtherSide);

    /// <summary>
    /// The member sells something to another member and settles into the conversation (read, archived,
    /// muted, pinned); sends a message request nobody answers; is one of three in a group; is the last
    /// one left in a conversation with a photo in it; has a support conversation; and leaves one
    /// conversation the other person then writes in. They block one member and are blocked by another.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();
        var third = await MemberAsync();
        var blocked = await MemberAsync();
        var blocker = await MemberAsync();

        // The listing: the other member asks, the member — the seller — answers.
        var listing = await OpenAsync(other.Client, member.Id, "MarketplaceListing", "Toyota Corolla 2018",
            "Seller: Amara Okafor");
        await SendAsync(other.Client, listing, "Is it still available?");
        await SendAsync(member.Client, listing, "Yes, come on Saturday.");

        await WithConversationAsync(listing, conversation =>
        {
            var now = DateTimeOffset.UtcNow;
            var them = UserId.From(member.Id);

            conversation.MarkRead(them, null, now).IsSuccess.Should().BeTrue();
            conversation.Archive(them, now).IsSuccess.Should().BeTrue();
            conversation.Mute(them, null, now).IsSuccess.Should().BeTrue();
            conversation.Pin(them, 0, now).IsSuccess.Should().BeTrue();
        });

        // A message request the member sent, which nobody answered.
        var request = await OpenAsync(member.Client, other.Id, "PrivateConversation", "Amara Okafor", null);
        await SendAsync(member.Client, request, "Hello, we met at the market.");

        // A group of three: the member, the other member and a third.
        var group = await OpenAsync(other.Client, third.Id, "MarketplaceListing", "A bicycle", null);
        await WithConversationAsync(group, conversation =>
            conversation.AddParticipant(UserId.From(member.Id), ParticipantRole.Observer, DateTimeOffset.UtcNow)
                .IsSuccess.Should().BeTrue());
        await SendAsync(member.Client, group, "Is the bell included?");

        // A conversation the other side has left: a photo, then the blocked member leaves it.
        var abandoned = await OpenAsync(member.Client, blocked.Id, "MarketplaceListing", "A camera", null);
        var photo = await UploadAsync(member.Client);
        await SendPhotoAsync(member.Client, abandoned, photo);
        await SendAsync(blocked.Client, abandoned, "Not interested, sorry.");
        await WithConversationAsync(abandoned, conversation =>
            conversation.RemoveParticipant(UserId.From(blocked.Id), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

        // A conversation the member left, which the third member wrote in afterwards.
        var left = await OpenAsync(third.Client, member.Id, "MarketplaceListing", "A lamp", null);
        await SendAsync(third.Client, left, "Still for sale?");
        await WithConversationAsync(left, conversation =>
        {
            conversation.RemoveParticipant(UserId.From(member.Id), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue();
            conversation.Close("left", DateTimeOffset.UtcNow);
        });
        await SeedMessageAsync(left, third.Id, "Said after you left.", DateTimeOffset.UtcNow.AddMinutes(1));

        // A support conversation, which only the platform opens.
        var support = await SeedSupportConversationAsync(member.Id, third.Id);

        // Blocks, both ways.
        (await member.Client.PostAsJsonAsync($"{Root}/block", new { userId = blocked.Id, reason = "spam" }, JsonOptions))
            .EnsureSuccessStatusCode();
        (await blocker.Client.PostAsJsonAsync($"{Root}/block", new { userId = member.Id, reason = "rude" }, JsonOptions))
            .EnsureSuccessStatusCode();

        await Factory.DrainOutboxAsync();

        var otherSide = (await ConversationAsync(listing)).ParticipantFor(UserId.From(other.Id))!;

        return new World(member, other, third, blocked, blocker, listing, request, group, abandoned, support, photo, otherSide);
    }

    private async Task<Member> MemberAsync()
    {
        var (_, auth) = await RegisterAndVerifyAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Member(auth.User.Id, client);
    }

    private static async Task<ConversationId> OpenAsync(
        HttpClient client, Guid recipientId, string type, string title, string? subtitle)
    {
        var response = await client.PostAsJsonAsync(Root, new
        {
            recipientId,
            context = new
            {
                type,
                entityId = Guid.NewGuid().ToString("D"),
                entityTitle = title,
                entitySubtitle = subtitle,
                entityImageMediaId = Guid.NewGuid()
            }
        }, JsonOptions);

        return ConversationId.From((await DataAsync(response)).GetProperty("conversationId").GetGuid());
    }

    private static async Task SendAsync(HttpClient client, ConversationId conversation, string text)
    {
        var response = await client.PostAsJsonAsync($"{Root}/{conversation.Value}/messages", new { text }, JsonOptions);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private static async Task SendPhotoAsync(HttpClient client, ConversationId conversation, Guid mediaId)
    {
        var response = await client.PostAsJsonAsync($"{Root}/{conversation.Value}/messages", new
        {
            type = "image",
            attachment = new
            {
                attachmentId = Guid.NewGuid(),
                type = "image",
                mediaAssetId = mediaId,
                mimeType = "image/png",
                sizeBytes = OnePixelPng.Length,
                width = 1,
                height = 1
            }
        }, JsonOptions);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    private static async Task<Guid> UploadAsync(HttpClient client)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "pixel.png");
        form.Add(new StringContent("image"), "kind");

        var response = await client.PostAsync("/api/v1/media/uploads/direct", form);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        var data = await DataAsync(response);

        return (data.TryGetProperty("mediaId", out var mediaId) ? mediaId : data.GetProperty("id")).GetGuid();
    }

    private async Task WithConversationAsync(ConversationId id, Action<Conversation> change)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        change(await db.Set<Conversation>().SingleAsync(conversation => conversation.Id == id));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>A message written straight to the table, at a chosen time, as a member who is still in.</summary>
    private async Task SeedMessageAsync(ConversationId id, Guid senderId, string text, DateTimeOffset at)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        db.Set<ConversationMessage>().Add(
            ConversationMessage.Send(ConversationMessageId.New(), id, UserId.From(senderId), text, at).Value);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task<ConversationId> SeedSupportConversationAsync(Guid memberId, Guid staffId)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var now = DateTimeOffset.UtcNow;

        var conversation = Conversation.Open(
            ConversationId.New(),
            ConversationContext.Create(ConversationType.From(ConversationTypeKeys.SupportTicket), "ticket-1", "Support", now),
            UserId.From(memberId),
            UserId.From(staffId),
            now).Value;

        db.Set<Conversation>().Add(conversation);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();

        return conversation.Id;
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────

    private Task<Conversation> ConversationAsync(ConversationId id) =>
        Factory.ReadAsync(db => db.Set<Conversation>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(conversation => conversation.Id == id));

    private Task<int> NotificationsAsync(Guid userId) =>
        Factory.ReadAsync(db => db.Set<Notification>().IgnoreQueryFilters()
            .CountAsync(row => row.RecipientUserId == UserId.From(userId)));

    private static async Task<JsonElement> ReadAsync(HttpClient client, string path) =>
        await DataAsync(await client.GetAsync(path));

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }
}
