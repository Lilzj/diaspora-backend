using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Contracts.V1.Requests;
using Diaspora.Modules.Media.Integration;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Conversations.Application.Services;

/// <summary>
/// Tells Media that a message has claimed the photograph sent with it (16 Dec 2026).
/// <para>
/// <b>Not optional.</b> Media sweeps assets nothing ever attached, so a photograph sent in a
/// conversation and never claimed would vanish a day later, from both sides of the
/// conversation. Claiming it for the message is also what lets
/// <see cref="ConversationMessageMediaPolicy"/> answer for it: that policy speaks for
/// <see cref="MediaOwnerType.Message"/>, and only a claimed asset has that owner.
/// </para>
/// <para>
/// <b>A failure here does not fail the send.</b> The message is already committed when this runs;
/// a message refused because Media was briefly unavailable is worse than a photograph at risk. Media
/// also refuses a claim from anybody who may not manage the asset, so a sender who names somebody
/// else's file claims nothing, and the conversation's participants are granted nothing.
/// </para>
/// </summary>
public sealed class ConversationMediaClaimer
{
    private readonly IMediaAttachments _media;
    private readonly ILogger<ConversationMediaClaimer> _logger;

    public ConversationMediaClaimer(IMediaAttachments media, ILogger<ConversationMediaClaimer> logger)
    {
        _media = media;
        _logger = logger;
    }

    /// <summary>Claims a message's attachment and, where there is one, its thumbnail.</summary>
    public async Task ClaimAsync(
        Guid messageId,
        Guid mediaAssetId,
        Guid? thumbnailMediaId,
        CancellationToken cancellationToken = default)
    {
        await ClaimOneAsync(messageId, mediaAssetId, cancellationToken);

        if (thumbnailMediaId is { } thumbnail && thumbnail != mediaAssetId)
        {
            await ClaimOneAsync(messageId, thumbnail, cancellationToken);
        }
    }

    private async Task ClaimOneAsync(Guid messageId, Guid mediaId, CancellationToken cancellationToken)
    {
        if (mediaId == Guid.Empty || messageId == Guid.Empty)
        {
            return;
        }

        try
        {
            var claimed = await _media.AttachAsync(
                new AttachMediaRequest
                {
                    MediaId = mediaId,
                    OwnerType = nameof(MediaOwnerType.Message),
                    OwnerId = messageId,
                    Role = MediaReferenceRoles.Attachment
                },
                cancellationToken);

            // A refusal comes back as a result, not an exception: somebody else's file, a deleted
            // one, or one already claimed by something else. Each leaves the photograph unreadable
            // to the other side, so it is worth a line in the log.
            if (claimed.IsFailure)
            {
                _logger.LogWarning(
                    "Media refused to let message {MessageId} claim {MediaId}: {ErrorCode}.",
                    messageId,
                    mediaId,
                    claimed.Error.Code);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A media claim must never fail a sent message. See the summary.
        catch (Exception exception)
        {
            _logger.LogWarning(
                exception,
                "Claiming media {MediaId} for message {MessageId} failed. The photograph is at risk of being swept.",
                mediaId,
                messageId);
        }
#pragma warning restore CA1031
    }
}
