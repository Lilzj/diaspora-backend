using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Conversations.Domain.Blocks;
using Diaspora.Modules.Conversations.Domain.Conversations;
using Diaspora.Modules.Conversations.Domain.Enums;
using Diaspora.Modules.Conversations.Domain.Identifiers;
using Diaspora.Modules.Conversations.Domain.Messages;
using Diaspora.Modules.Conversations.Domain.ValueObjects;
using Diaspora.Modules.Conversations.Extensibility;
using Diaspora.Modules.Media.Integration;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Conversations.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class ConversationsPrivacy
{
    public const string Module = ConversationsModuleMetadata.Name;

    public const string ConversationsDataSet = "conversations";
    public const string AbandonedConversationsDataSet = "conversations nobody else was still in";
    public const string AbandonedMessagesDataSet = "messages in conversations nobody else was still in";
    public const string MessagesDataSet = "messages you sent";
    public const string SupportConversationsDataSet = "support and appeal conversations";
    public const string BlocksDataSet = "members you blocked";
    public const string MessagesExportDataSet = "messages";
    public const string BlocksOfYouDataSet = "members who blocked you";

    /// <summary>Why a conversation the erasure leaves fewer than two people in is closed.</summary>
    public const string ClosedReason = "A member of this conversation deleted their account.";

    public const string MessagesReason =
        "The people you wrote to keep the conversation; your messages show you as a deleted member.";

    public const string SupportReason =
        "Kept with the support team or the appeal they belong to, as they are.";

    public const string BlocksOfYouReason =
        "Whether another member blocked you is their private decision, and it is not shared.";
}

/// <summary>
/// Erases a member's side of every conversation — 21 Dec 2026, PR 4a, owner's decisions 4 and Q14.
/// <para>
/// <b>The other person keeps the conversation.</b> In every conversation somebody else is still in,
/// the member's name and photo come out of the context snapshot (<see cref="Conversation.RedactContext"/>),
/// they leave (<see cref="Conversation.RemoveParticipant"/>, which tells the others' screens) and
/// everything that was only theirs — archive, mute, pin, read and delivery positions, unread count,
/// reminders — is cleared (<see cref="Conversation.ForgetParticipantState"/>). Their row stays, marked
/// left: it is the other side's record of who they spoke to. A conversation left with fewer than two
/// people in it is closed, read-only, and the others are told; a one-to-one conversation always is.
/// A message request the member sent and nobody answered stays for its recipient, closed.
/// </para>
/// <para>
/// <b>Their messages stay</b>, with their identifier, which now resolves as "Deleted member": both
/// sides of a conversation are the other person's to keep (decision 4). <b>A conversation nobody else
/// is still in goes</b>, purged with every message, and the messages' stored files erased first by
/// owner. Support and Trust-appeal conversations are kept as they are.
/// </para>
/// <para>
/// <b>Their blocks go</b>, quietly: announcing each would publish an "unblocked" that never happened.
/// Blocks other members placed on them are those members' decisions and stay (Q6); they are not
/// reported here either, because a count would tell the member who blocked them.
/// </para>
/// <para>
/// One phase. The closure's notice reads the conversation, which stays; nothing purged raises an
/// event. A conversation is concurrency-checked, so the other person acting at the same moment fails
/// the save, nothing of it is kept, and the next run finishes the job.
/// </para>
/// </summary>
public sealed class ConversationsDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IMediaAttachments _media;
    private readonly IClock _clock;

    public ConversationsDataErasureProvider(
        DiasporaDbContext dbContext, IErasurePurge purge, IMediaAttachments media, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _clock = clock;
    }

    public string Module => ConversationsPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        if (plan.Leaving.Count + plan.Abandoned.Count + plan.Blocks.Count > 0)
        {
            await CarryOutAsync(member, plan, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>The one phase: files, then every change staged, then one save.</summary>
    private async Task CarryOutAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        await _dbContext.SaveStagedAsync(
            async () =>
            {
                // Outside effects first: the stored files of the messages that go.
                foreach (var message in plan.AbandonedMessages.Where(HoldsAFile))
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.Message, message.Id.Value, cancellationToken);
                }

                foreach (var conversation in plan.Leaving)
                {
                    // The snapshot first, so the closure notice the others get carries no name.
                    conversation.RedactContext(member, now);

                    if (conversation.HasActiveParticipant(member))
                    {
                        conversation.RemoveParticipant(member, now);
                    }

                    conversation.ForgetParticipantState(member, now);

                    if (!conversation.IsClosed && conversation.ActiveParticipants.Count() < 2)
                    {
                        conversation.Close(ConversationsPrivacy.ClosedReason, now);
                    }
                }

                _purge.PurgeRange(plan.AbandonedMessages);
                _purge.PurgeRange(plan.Abandoned);

                // No AnnounceRemoval: it would publish an "unblocked" that never happened.
                _dbContext.Set<ConversationBlock>().RemoveRange(plan.Blocks);
            },
            cancellationToken);
    }

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var query = _dbContext.Set<Conversation>().IgnoreQueryFilters()
            .Where(conversation => conversation.Participants.Any(participant => participant.UserId == member));

        var conversations = await (tracking ? query : query.AsNoTracking()).ToListAsync(cancellationToken);

        var support = conversations.Where(IsSupportOrAppeal).ToList();
        var theirs = conversations.Where(conversation => !IsSupportOrAppeal(conversation)).ToList();

        // Nobody else still in it: everyone else has left, or there never was anyone else.
        var abandoned = theirs
            .Where(conversation => !conversation.Participants.Any(participant =>
                participant.UserId != member && participant.IsActive))
            .ToList();

        var kept = theirs.Except(abandoned).ToList();

        var abandonedIds = abandoned.Select(conversation => conversation.Id).ToList();

        var messages = abandonedIds.Count == 0
            ? []
            : await Read(_dbContext.Set<ConversationMessage>().IgnoreQueryFilters()
                    .Where(message => abandonedIds.Contains(message.ConversationId)), tracking)
                .ToListAsync(cancellationToken);

        var keptIds = kept.Select(conversation => conversation.Id).ToList();

        var sent = keptIds.Count == 0
            ? 0
            : await _dbContext.Set<ConversationMessage>().IgnoreQueryFilters().AsNoTracking()
                .CountAsync(message => message.SenderId == member && keptIds.Contains(message.ConversationId),
                    cancellationToken);

        var blocks = await Read(_dbContext.Set<ConversationBlock>()
                .Where(block => block.BlockerUserId == member), tracking)
            .ToListAsync(cancellationToken);

        return new Plan(
            Leaving: [.. kept.Where(conversation => StillHolds(conversation, member))],
            Abandoned: abandoned,
            AbandonedMessages: messages,
            MessagesKept: sent,
            Support: support.Count,
            Blocks: blocks);
    }

    /// <summary>
    /// Whether the conversation still holds anything of the member's own that the erasure takes out:
    /// they have not left, something of theirs is still recorded, their name is in the snapshot, or it
    /// is still open with fewer than two people in it. False on a second run.
    /// </summary>
    private static bool StillHolds(Conversation conversation, UserId member) =>
        conversation.ParticipantFor(member) is { } participant
        && (participant.IsActive
            || participant.HoldsState
            || conversation.ContextNames(member)
            || (!conversation.IsClosed && conversation.ActiveParticipants.Count() < 2));

    private static bool IsSupportOrAppeal(Conversation conversation) =>
        conversation.Context.Type.Is(ConversationTypeKeys.SupportTicket)
        || conversation.Context.Type.Is(ConversationTypeKeys.TrustAppeal);

    /// <summary>
    /// A message that carries, or carried, a file Media may hold for it. A deleted message has dropped
    /// its reference but keeps its kind, and its file may still be claimed under it.
    /// </summary>
    private static bool HoldsAFile(ConversationMessage message) =>
        message.Attachment is not null
        || message.Kind is MessageKind.Image or MessageKind.Voice or MessageKind.Document or MessageKind.Video;

    private static IQueryable<T> Read<T>(IQueryable<T> query, bool tracking)
        where T : class =>
        tracking ? query : query.AsNoTracking();

    private static IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        new(ConversationsPrivacy.Module, ConversationsPrivacy.ConversationsDataSet,
            plan.Leaving.Count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, plan.Leaving.Count),
        Deleted(ConversationsPrivacy.AbandonedConversationsDataSet, plan.Abandoned.Count),
        Deleted(ConversationsPrivacy.AbandonedMessagesDataSet, plan.AbandonedMessages.Count),
        plan.MessagesKept == 0
            ? new(ConversationsPrivacy.Module, ConversationsPrivacy.MessagesDataSet, ErasureOutcome.NothingHeld, 0)
            : new(ConversationsPrivacy.Module, ConversationsPrivacy.MessagesDataSet, ErasureOutcome.Retained,
                plan.MessagesKept, ConversationsPrivacy.MessagesReason),
        plan.Support == 0
            ? new(ConversationsPrivacy.Module, ConversationsPrivacy.SupportConversationsDataSet, ErasureOutcome.NothingHeld, 0)
            : new(ConversationsPrivacy.Module, ConversationsPrivacy.SupportConversationsDataSet, ErasureOutcome.Retained,
                plan.Support, ConversationsPrivacy.SupportReason),
        Deleted(ConversationsPrivacy.BlocksDataSet, plan.Blocks.Count),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(ConversationsPrivacy.Module, dataSet,
            count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>What one erasure of this member will do, read once.</summary>
    /// <param name="Leaving">Conversations somebody else is still in that hold something of the member's.</param>
    /// <param name="Abandoned">Conversations nobody else is still in, purged.</param>
    /// <param name="AbandonedMessages">Every message in those, whoever sent it.</param>
    /// <param name="MessagesKept">The member's messages in conversations the others keep.</param>
    /// <param name="Support">Support and appeal conversations, kept as they are.</param>
    /// <param name="Blocks">The member's own blocks.</param>
    private sealed record Plan(
        List<Conversation> Leaving,
        List<Conversation> Abandoned,
        List<ConversationMessage> AbandonedMessages,
        int MessagesKept,
        int Support,
        List<ConversationBlock> Blocks);
}

/// <summary>
/// Gives a member back their conversations — 21 Dec 2026, PR 4a, owner's decisions 7 and Q14.
/// <para>
/// <b>Whole conversations, both sides</b>, every message the member could see until they left: when
/// it was sent, whether it was theirs (<c>fromYou</c>), and for anybody else's the sender's name as the
/// conversation shows it — <b>never another member's identifier</b>. The text, the attachment's name,
/// kind and size, what it replied to, and whether it was edited or deleted. Each conversation with what
/// it is about, its state and the member's own settings in it; the members they blocked, by name.
/// </para>
/// <para>
/// <b>Withheld, every time:</b> whether other members blocked them. It is those members' private
/// decision, and a section that appeared only when somebody had would say so.
/// </para>
/// </summary>
public sealed class ConversationsDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IConversationParticipantDirectory _directory;

    public ConversationsDataExportProvider(
        DiasporaDbContext dbContext, IConversationParticipantDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(directory);

        _dbContext = dbContext;
        _directory = directory;
    }

    public string Module => ConversationsPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var conversations = await _dbContext.Set<Conversation>().IgnoreQueryFilters().AsNoTracking()
            .Where(conversation => !conversation.IsDeleted
                                   && conversation.Participants.Any(participant => participant.UserId == member))
            .OrderBy(conversation => conversation.CreatedAt)
            .ToListAsync(cancellationToken);

        var ids = conversations.Select(conversation => conversation.Id).ToList();

        var messages = ids.Count == 0
            ? []
            : await _dbContext.Set<ConversationMessage>().IgnoreQueryFilters().AsNoTracking()
                .Where(message => !message.IsDeleted && ids.Contains(message.ConversationId))
                .OrderBy(message => message.SentAt)
                .ToListAsync(cancellationToken);

        var blocks = await _dbContext.Set<ConversationBlock>().AsNoTracking()
            .Where(block => block.BlockerUserId == member)
            .OrderBy(block => block.BlockedAt)
            .ToListAsync(cancellationToken);

        // Everybody the member spoke to or blocked, named as the conversation names them.
        var others = conversations
            .SelectMany(conversation => conversation.Participants)
            .Select(participant => participant.UserId)
            .Concat(blocks.Select(block => block.BlockedUserId))
            .Where(other => other != member)
            .Distinct()
            .ToList();

        var names = others.Count == 0
            ? new Dictionary<Guid, string?>()
            : (await _directory.ResolveAsync(others, cancellationToken))
                .ToDictionary(entry => entry.Key, entry => entry.Value.DisplayName);

        // Up to when they left: a member who left sees nothing said after it.
        var seenUntil = conversations.ToDictionary(
            conversation => conversation.Id,
            conversation => conversation.ParticipantFor(member)?.LeftAt);

        return
        [
            Section(ConversationsPrivacy.ConversationsDataSet,
                conversations.Select(conversation => ConversationRecord(conversation, member))),
            Section(ConversationsPrivacy.MessagesExportDataSet,
                messages
                    .Where(message => seenUntil.GetValueOrDefault(message.ConversationId) is not { } left
                                      || message.SentAt <= left)
                    .Select(message => MessageRecord(message, member, names))),
            Section(ConversationsPrivacy.BlocksDataSet,
                blocks.Select(block => BlockRecord(block, names))),
            ExportSection.Withheld(
                ConversationsPrivacy.Module, ConversationsPrivacy.BlocksOfYouDataSet, ConversationsPrivacy.BlocksOfYouReason),
        ];
    }

    private static Dictionary<string, object?> ConversationRecord(Conversation conversation, UserId member)
    {
        var participant = conversation.ParticipantFor(member);

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["conversationId"] = conversation.Id.Value,
            ["about"] = conversation.Context.Type.Key,
            ["title"] = conversation.Context.EntityTitle,
            ["subtitle"] = conversation.Context.EntitySubtitle,
            ["status"] = conversation.Status.ToString(),
            ["closedAt"] = conversation.ClosedAt,
            ["yourRole"] = participant?.Role.ToString(),
            ["joinedAt"] = participant?.JoinedAt,
            ["leftAt"] = participant?.LeftAt,
            ["archived"] = participant?.IsArchived,
            ["muted"] = participant?.IsMuted,
            ["pinned"] = participant?.IsPinned,
            ["startedAt"] = conversation.CreatedAt,
        };
    }

    private static Dictionary<string, object?> MessageRecord(
        ConversationMessage message, UserId member, Dictionary<Guid, string?> names)
    {
        var fromYou = message.SenderId == member;

        return new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["conversationId"] = message.ConversationId.Value,
            ["sentAt"] = message.SentAt,
            ["fromYou"] = fromYou,
            ["from"] = fromYou || message.SenderId is not { } sender ? null : names.GetValueOrDefault(sender.Value),
            ["kind"] = message.Kind.ToString(),
            ["text"] = message.Body,
            ["attachment"] = message.Attachment is { } attachment
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = attachment.Kind.ToString(),
                    ["fileName"] = attachment.FileName,
                    ["mimeType"] = attachment.MimeType,
                    ["sizeBytes"] = attachment.SizeBytes,
                    ["caption"] = attachment.Caption,
                }
                : null,
            ["replyTo"] = message.ReplyTo is { } reply
                ? new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["preview"] = reply.PreviewText,
                    ["toYou"] = reply.SenderId == member,
                }
                : null,
            ["edited"] = message.IsEdited,
            ["editedAt"] = message.EditedAt,
            ["status"] = message.Status.ToString(),
            ["deletedAt"] = message.WithdrawnAt,
        };
    }

    private static Dictionary<string, object?> BlockRecord(ConversationBlock block, Dictionary<Guid, string?> names) =>
        new(StringComparer.Ordinal)
        {
            ["member"] = names.GetValueOrDefault(block.BlockedUserId.Value),
            ["reason"] = block.Reason,
            ["blockedAt"] = block.BlockedAt,
        };

    private static ExportSection Section(string dataSet, IEnumerable<Dictionary<string, object?>> records) =>
        new(ConversationsPrivacy.Module, dataSet, [.. records]);
}
