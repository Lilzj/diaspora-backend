using System.Security.Cryptography;
using System.Text;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Domain.Notifications;

/// <summary>
/// The identifier of the message one published fact makes, for one person, under one rule.
/// <para>
/// <b>Worked out rather than drawn, and that is what makes a fact delivered twice one message</b>
/// (22 Dec 2026). The outbox delivers at least once. A repeat arrives at the identifier the first
/// delivery used and finds the message already there; when neither can see the other yet, the primary
/// key lets only one of them be saved.
/// </para>
/// <para>
/// The subject is part of it because one fact could tell one person about two things under one rule, and
/// those are two messages.
/// </para>
/// <para>
/// RFC 9562 version 8 over SHA-256, like <c>MonetizationOfferKey</c> and for its reasons.
/// </para>
/// </summary>
public static class NotificationIdentity
{
    public static NotificationId For(
        Guid eventId, string ruleKey, UserId recipientUserId, NotificationSource source)
    {
        // Every fact without an identifier would be the same fact, and only the first would be told.
        ArgumentOutOfRangeException.ThrowIfEqual(eventId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleKey);
        ArgumentNullException.ThrowIfNull(recipientUserId);
        ArgumentNullException.ThrowIfNull(source);

        Span<byte> hash = stackalloc byte[32];

        SHA256.HashData(
            Encoding.UTF8.GetBytes(
                $"diaspora.notifications/{eventId:N}|{recipientUserId.Value:N}|{ruleKey}|{source.DeduplicationKey}"),
            hash);

        var bytes = hash[..16];

        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        return NotificationId.From(new Guid(bytes, bigEndian: true));
    }
}
