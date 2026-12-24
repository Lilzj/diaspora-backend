using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Options;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Notifications.Application.Services;

/// <summary>
/// Everything about a member that rendering and routing need, resolved once per dispatch.
/// <para>
/// <b>One lookup, not three.</b> The renderer wants a language, quiet hours want a time zone, the
/// policy resolver wants the whole preference record — and all three come from the same row. Loading
/// it once and passing this around keeps a dispatch at one preference query however many rules match.
/// </para>
/// <para>
/// A member may have no row. What they get then is what the defaults say, so the absence of a row never
/// changes what a member receives — only what they can change.
/// </para>
/// </summary>
public sealed record NotificationRecipientContext
{
    public required UserId UserId { get; init; }

    /// <summary>
    /// The member's settings, or what the defaults come to for a member who has saved none. Those are never
    /// saved from here.
    /// </summary>
    public required NotificationPreference Settings { get; init; }

    public required string Language { get; init; }

    public required string TimeZoneId { get; init; }

    public static NotificationRecipientContext For(
        UserId userId, NotificationPreference? preference, IOptions<NotificationOptions> options)
    {
        ArgumentNullException.ThrowIfNull(userId);
        ArgumentNullException.ThrowIfNull(options);

        var settings = preference ?? NotificationPreference.CreateDefault(
            NotificationPreferenceId.From(Guid.Empty),
            userId,
            DateTimeOffset.UnixEpoch,
            options.Value.DefaultLanguage,
            options.Value.DefaultTimeZoneId);

        return new NotificationRecipientContext
        {
            UserId = userId,
            Settings = settings,
            Language = settings.Language,
            TimeZoneId = settings.TimeZoneId
        };
    }
}
