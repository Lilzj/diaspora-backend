using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Extensibility.Digests;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Notifications.Application.Digests;

/// <summary>
/// Makes one push out of everything that waits for a member, once a day or once a week.
/// <para>
/// <b>Until 22 Dec 2026 a digest was stored and nothing sent it</b>, so six kinds of message never reached
/// a phone. It goes out as one of its own messages now. The newest carries it, the delivery sweep sends it
/// like any other push, and the rest are recorded as part of it.
/// </para>
/// <para>
/// <b>It cannot go out twice.</b> Every waiting message gets its digest in one save, so a second pass finds
/// nothing waiting. A second server that read the same messages loses on their revision, and its digest is
/// undone with the rest.
/// </para>
/// <para>
/// <b>The member's settings are read again here</b>, because they had until morning to change them.
/// </para>
/// </summary>
public sealed class NotificationDigestRunner
{
    private const NotificationChannelKind Push = NotificationChannelKind.Push;

    /// <summary>Messages one push can stand for. Any over it wait for the next.</summary>
    private const int MaxMessages = 1000;

    /// <summary>
    /// How late a push may still go out. After that it waits for the next one: a member who has moved from
    /// one time zone to another, or a server that was down all morning, should not make eight o'clock noon.
    /// </summary>
    private static readonly TimeSpan MaxLateness = TimeSpan.FromHours(3);

    /// <summary>The least time between two. A member who changes the hour still gets one a day.</summary>
    private static readonly TimeSpan MinInterval = TimeSpan.FromHours(12);

    private readonly IHeldNotifications _held;
    private readonly INotificationPreferenceRepository _preferences;
    private readonly INotificationCategoryRepository _categories;
    private readonly INotificationDigestRepository _digests;
    private readonly IDigestGenerator _generator;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IOptions<NotificationOptions> _options;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly ILogger<NotificationDigestRunner> _logger;

    public NotificationDigestRunner(
        IHeldNotifications held,
        INotificationPreferenceRepository preferences,
        INotificationCategoryRepository categories,
        INotificationDigestRepository digests,
        IDigestGenerator generator,
        IUnitOfWork unitOfWork,
        IOptions<NotificationOptions> options,
        IGuidGenerator guids,
        IClock clock,
        ILogger<NotificationDigestRunner> logger)
    {
        _held = held;
        _preferences = preferences;
        _categories = categories;
        _digests = digests;
        _generator = generator;
        _unitOfWork = unitOfWork;
        _options = options;
        _guids = guids;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>
    /// Puts one member's push together, or moves what waits to the next one. Returns whether there is a push
    /// to send, which <c>NotificationDeliveryRunner</c> then does.
    /// </summary>
    public async Task<bool> RunAsync(UserId recipientUserId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipientUserId);

        var now = _clock.UtcNow;
        var waiting = await _held.ListHeldAsync(recipientUserId, MaxMessages, cancellationToken);

        if (waiting.Count == 0)
        {
            return false;
        }

        var preference = await _preferences.FindAsync(recipientUserId, cancellationToken);
        var settings = NotificationRecipientContext.For(recipientUserId, preference, _options).Settings;

        if (settings.NextDigestAfter(now) is { } next
            && await MustWaitAsync(settings, now, cancellationToken))
        {
            foreach (var message in waiting)
            {
                message.HoldForDigest(_guids.NewSequentialGuid(), Push, next, now);
            }

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            return false;
        }

        var muted = await MutedAsync(waiting, settings, cancellationToken);
        var news = new List<Notification>(waiting.Count);

        foreach (var message in waiting)
        {
            if (ReasonToLeaveOut(message, settings, muted, now) is { } reason)
            {
                message.Suppress(_guids.NewSequentialGuid(), Push, reason, now);
            }
            else
            {
                news.Add(message);
            }
        }

        var hasPush = news.Count > 0 && await GatherAsync(news, settings, now, cancellationToken);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return hasPush;
    }

    /// <summary>
    /// Whether this is a bad moment. Do not disturb holds what waits rather than dropping it: the member
    /// said not now, and has yet to say when.
    /// </summary>
    private async Task<bool> MustWaitAsync(
        NotificationPreference settings, DateTimeOffset now, CancellationToken cancellationToken) =>
        settings.DoNotDisturb
        || settings.AfterQuietHours(now) > now
        || settings.NextDigestAfter(now - MaxLateness) > now
        || await _digests.ExistsSinceAsync(settings.UserId, now - MinInterval, cancellationToken);

    /// <summary>
    /// The categories among these that the member does not want pushed. One they may not mute is not among
    /// them, as in <see cref="DeliveryPolicyResolver"/>.
    /// </summary>
    private async Task<HashSet<string>> MutedAsync(
        IReadOnlyList<Notification> waiting,
        NotificationPreference settings,
        CancellationToken cancellationToken)
    {
        var muted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var key in waiting.Select(message => message.CategoryKey).Distinct(StringComparer.Ordinal))
        {
            if (!settings.CategoryFor(key).Allows(Push)
                && (await _categories.FindByKeyAsync(key, cancellationToken))?.IsMandatory != true)
            {
                muted.Add(key);
            }
        }

        return muted;
    }

    private static string? ReasonToLeaveOut(
        Notification message, NotificationPreference settings, HashSet<string> muted, DateTimeOffset now)
    {
        if (!settings.Digest.IsActive)
        {
            return SuppressionReasons.DigestDisabled;
        }

        if (!settings.IsChannelEnabled(Push))
        {
            return SuppressionReasons.ChannelDisabled;
        }

        if (muted.Contains(message.CategoryKey))
        {
            return SuppressionReasons.CategoryMuted;
        }

        return message.IsUnread && !message.ShouldExpireAt(now) ? null : SuppressionReasons.NoLongerNew;
    }

    private async Task<bool> GatherAsync(
        List<Notification> news,
        NotificationPreference settings,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var start = now - settings.Digest.Window;
        var oldest = news[^1].CreatedAt;

        var digest = await _generator.GenerateAsync(
            new DigestRequest
            {
                RecipientUserId = settings.UserId,
                Frequency = settings.Digest.Frequency,
                WindowStart = oldest < start ? oldest : start,
                WindowEnd = now,
                Language = settings.Language,
                Messages = news
            },
            cancellationToken);

        if (digest.IsFailure)
        {
            // Nothing is claimed, so it all still waits and the next pass tries again.
            _logger.LogError(
                "No digest could be made of {Count} waiting messages: {Error}.", news.Count, digest.Error.Code);

            return false;
        }

        var digestId = digest.Value.Id.Value;

        news[0].CarryDigest(Push, digestId, now);

        foreach (var message in news.Skip(1))
        {
            message.FoldIntoDigest(_guids.NewSequentialGuid(), Push, digestId, now);
        }

        return true;
    }
}
