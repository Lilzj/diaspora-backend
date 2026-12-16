using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Conversations.Domain.Conversations;
using Diaspora.Modules.Conversations.Domain.Identifiers;
using Diaspora.Modules.Conversations.Domain.Messages;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.Conversations.Application.Services;

/// <summary>
/// Who may see a photograph sent in a conversation: the people in it (16 Dec 2026).
/// <para>
/// <b>The rule that was missing.</b> A message could carry an attachment, and Media held the
/// bytes, but nothing told Media who a message's attachment is for. A chat photograph is private
/// to its uploader, so without this the person it was sent to got a broken image, and the client
/// refused photographs outright. Housing, Marketplace and Providers each answer the same question
/// for their own owner types; this answers it for <see cref="MediaOwnerType.Message"/>.
/// </para>
/// <para>
/// <b>Read only, and only for an active participant.</b> Editing and deleting a file stay with
/// whoever uploaded it. A deleted or withdrawn message abstains, which leaves the photograph with
/// its sender alone, as it was before it was sent. Somebody who has left the conversation, or was
/// never in it, is not granted anything: <c>GetForParticipantAsync</c> answers null for both, the
/// same door every conversation handler goes through.
/// </para>
/// </summary>
public sealed class ConversationMessageMediaPolicy : IMediaAccessPolicy
{
    private readonly IConversationMessageRepository _messages;
    private readonly IConversationRepository _conversations;

    public ConversationMessageMediaPolicy(
        IConversationMessageRepository messages,
        IConversationRepository conversations)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(conversations);

        _messages = messages;
        _conversations = conversations;
    }

    public MediaOwnerType OwnerType => MediaOwnerType.Message;

    public async Task<MediaAccessDecision> EvaluateAsync(
        MediaAccessRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.RequestedLevel is not MediaAccessLevel.Read || request.Caller is null)
        {
            return MediaAccessDecision.Abstain();
        }

        var message = await _messages.GetAsync(
            ConversationMessageId.From(request.OwnerId), cancellationToken);

        if (message is null || message.IsDeleted || message.WithdrawnAt is not null)
        {
            return MediaAccessDecision.Abstain();
        }

        var conversation = await _conversations.GetForParticipantAsync(
            message.ConversationId, request.Caller, cancellationToken);

        return conversation is null
            ? MediaAccessDecision.Abstain()
            : MediaAccessDecision.Allow("The caller takes part in the conversation this was sent in.");
    }
}
