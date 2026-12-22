using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Errors;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Policies;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Digests;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Notifications.Infrastructure.Digests;

/// <summary>
/// Collects the messages put aside for a member's digest into one summary.
/// <para>
/// <b>Channel-independent, as the brief requires.</b> This produces a list of things that happened, and
/// says nothing about what carries it to the member.
/// </para>
/// <para>
/// <b>Only messages put aside for a digest are collected.</b> Sweeping up everything in the
/// window would re-summarise messages the member already received individually — which reads as the
/// platform repeating itself, and is exactly the experience a digest exists to prevent.
/// </para>
/// <para>
/// <b>Newest first, capped, and the total is kept.</b> A window holding two hundred reactions shows
/// the first fifty and says there were two hundred, because a digest that reprints everything is the
/// thing it replaces.
/// </para>
/// </summary>
public sealed class DefaultDigestGenerator : IDigestGenerator
{
    private readonly INotificationChannels _notifications;
    private readonly INotificationDigestRepository _digests;
    private readonly INotificationPreferenceRepository _preferences;
    private readonly IOptions<NotificationOptions> _options;
    private readonly IGuidGenerator _guids;

    public DefaultDigestGenerator(
        INotificationChannels notifications,
        INotificationDigestRepository digests,
        INotificationPreferenceRepository preferences,
        IOptions<NotificationOptions> options,
        IGuidGenerator guids)
    {
        _notifications = notifications;
        _digests = digests;
        _preferences = preferences;
        _options = options;
        _guids = guids;
    }

    public async Task<Result<NotificationDigest>> GenerateAsync(
        DigestRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var messages = request.Messages ?? await _notifications.ListForDigestAsync(
            request.RecipientUserId,
            request.WindowStart,
            request.WindowEnd,
            request.CategoryKey,
            NotificationLimits.MaxDigestEntries * 4,
            cancellationToken);

        if (messages.Count == 0)
        {
            return Result.Failure<NotificationDigest>(NotificationErrors.DigestEmpty);
        }

        var language = request.Language
                       ?? (await _preferences.FindAsync(request.RecipientUserId, cancellationToken))?.Language
                       ?? _options.Value.DefaultLanguage;

        var digest = NotificationDigest.Assemble(
            Domain.Identifiers.NotificationDigestId.From(_guids.NewSequentialGuid()),
            request.RecipientUserId,
            request.Frequency,
            request.WindowStart,
            request.WindowEnd,
            request.WindowEnd,
            messages.OrderByDescending(notification => notification.CreatedAt).Select(ToEntry),
            language,
            request.CategoryKey,
            request.CountryCode);

        if (digest.IsFailure)
        {
            return digest;
        }

        await _digests.AddAsync(digest.Value, cancellationToken);

        return digest;
    }

    private DigestEntry ToEntry(Notification notification) =>
        DigestEntry.Create(
            _guids.NewSequentialGuid(),
            notification.Id,
            notification.CategoryKey,
            notification.Content.Title,
            notification.Content.PushBody,
            notification.PrimaryLink?.Route,
            notification.CreatedAt);
}
