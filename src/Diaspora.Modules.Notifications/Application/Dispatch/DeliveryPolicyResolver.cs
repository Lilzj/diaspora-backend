using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Policies;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Extensibility.Throttling;
using Diaspora.Modules.Notifications.Infrastructure.Channels;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Notifications.Application.Dispatch;

/// <summary>
/// Decides, for each channel, whether a message goes now, later, into the daily push, or nowhere.
/// <para>
/// <b>The single most important class in the module, and the one place any of these questions is
/// answered.</b> Nine inputs — the rule, the category, the priority, the member's channel switch,
/// their category switch, their quiet hours, their do-not-disturb, their digest schedule and whether
/// a transport exists — collapse into one of five outcomes per channel. Spreading that over the
/// dispatcher, the channels and the digest builder is how a platform ends up honouring quiet hours
/// on push and ignoring them on email.
/// </para>
/// <para>
/// <b>The order of the checks is the policy.</b> An unsubscribe before the Critical override, because it is
/// the one choice Critical does not pass (owner, 23 Dec 2026). Critical override next, because everything after
/// it is a member preference that Critical ignores. Then the rule's own suppression, because a rule
/// that says "record only" should not consult a preference at all. Then the member's switches, then
/// timing. Reordering any two of these changes what the platform does at three in the morning.
/// </para>
/// </summary>
public sealed class DeliveryPolicyResolver
{
    private readonly NotificationChannelRegistry _channels;
    private readonly INotificationThrottle _throttle;
    private readonly IClock _clock;

    public DeliveryPolicyResolver(
        NotificationChannelRegistry channels, INotificationThrottle throttle, IClock clock)
    {
        _channels = channels;
        _throttle = throttle;
        _clock = clock;
    }

    /// <summary>
    /// The plan for every channel the rule proposes, plus the inbox.
    /// <para>
    /// The inbox is always planned, whatever the rule says, because a message that exists nowhere a
    /// member can find it is a message that did not happen — and the audit trail is the reason this
    /// module keeps notifications at all.
    /// </para>
    /// </summary>
    /// <param name="stream">See <see cref="NotificationTrigger.Stream"/>.</param>
    public async Task<IReadOnlyList<ChannelPlan>> ResolveAsync(
        NotificationRecipientContext recipient,
        NotificationRule rule,
        NotificationCategory? category,
        NotificationPriority priority,
        DateTimeOffset? scheduledFor,
        NotificationStream? stream = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipient);
        ArgumentNullException.ThrowIfNull(rule);

        var now = _clock.UtcNow;
        var plans = new List<ChannelPlan>(4);
        var proposed = Proposed(rule);

        foreach (var channel in proposed)
        {
            plans.Add(await ResolveChannelAsync(
                recipient, channel, rule, category, priority, scheduledFor, stream, now, cancellationToken));
        }

        return plans;
    }

    /// <summary>
    /// The channels to consider: whatever the rule proposes, with the inbox always included.
    /// </summary>
    private static List<NotificationChannelKind> Proposed(NotificationRule rule)
    {
        var channels = rule.Channels.ToList();

        if (!channels.Contains(NotificationChannelKind.InApp))
        {
            channels.Insert(0, NotificationChannelKind.InApp);
        }

        return channels;
    }

    private async Task<ChannelPlan> ResolveChannelAsync(
        NotificationRecipientContext recipient,
        NotificationChannelKind channel,
        NotificationRule rule,
        NotificationCategory? category,
        NotificationPriority priority,
        DateTimeOffset? scheduledFor,
        NotificationStream? stream,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // ── 1. Is there anything to send with? ──────────────────────────────────────────────
        // Asked first because it is a fact about the deployment rather than about the member, and
        // because recording Unsupported once is far better than failing eight times up a ladder.
        if (channel != NotificationChannelKind.InApp && !_channels.IsDeliverable(channel))
        {
            return ChannelPlan.Unsupported(channel, now);
        }

        // ── 2. Silent never leaves the inbox ────────────────────────────────────────────────
        if (priority == NotificationPriority.Silent && channel != NotificationChannelKind.InApp)
        {
            return ChannelPlan.Suppress(channel, SuppressionReasons.SilentPriority, now);
        }

        // ── 3. The member's own choices ─────────────────────────────────────────────────────
        if (ChosenAgainst(
                recipient.Settings,
                channel,
                rule.Key,
                rule.CategoryKey,
                priority,
                category?.IsMandatory == true) is { } choice)
        {
            return ChannelPlan.Suppress(channel, choice, now);
        }

        // ── 4. The rule's own policy ────────────────────────────────────────────────────────
        if (rule.Policy == DeliveryPolicy.Suppressed && channel != NotificationChannelKind.InApp)
        {
            return ChannelPlan.Suppress(channel, SuppressionReasons.RulePolicy, now);
        }

        // ── 5. The daily push ───────────────────────────────────────────────────────────────
        // Only a push waits for it, because one push is what goes out in the end: an email held here would
        // never be sent as one. Priority decides whether a push may wait at all: nobody's daily push should
        // be where they learn their account was compromised. A scheduled message may not either, because it
        // has a moment of its own and would arrive after it.
        if (channel == NotificationChannelKind.Push
            && NotificationPriorityPolicy.CanBeDigested(priority)
            && rule.Policy != DeliveryPolicy.Scheduled
            && await HoldAsync(recipient, rule, category, stream, now, cancellationToken) is { } held)
        {
            return held;
        }

        // ── 6. Throttling ───────────────────────────────────────────────────────────────────
        if (!await _throttle.TryAcquireAsync(
                recipient.UserId, channel, priority, cancellationToken))
        {
            return ChannelPlan.Suppress(channel, SuppressionReasons.Throttled, now);
        }

        // ── 7. When ─────────────────────────────────────────────────────────────────────────
        var deliverAfter = scheduledFor is { } scheduled && scheduled > now ? scheduled : now;

        // Quiet hours defer rather than suppress. A message held until 07:00 still arrives; one
        // suppressed for being sent at 03:00 never does, and the member is not told either way.
        if (!NotificationPriorityPolicy.OverridesQuietHours(priority)
            && channel != NotificationChannelKind.InApp)
        {
            deliverAfter = recipient.Settings.AfterQuietHours(deliverAfter);
        }

        return deliverAfter > now
            ? ChannelPlan.Defer(channel, deliverAfter)
            : ChannelPlan.Send(channel, now);
    }

    /// <summary>
    /// What the member's own settings say against a message on this channel, or null when they let it pass.
    /// <para>
    /// <b>Asked twice about an email.</b> When it is planned, and when it goes out, which for a reminder is days
    /// later: whoever has switched their emails off since then has switched that one off too.
    /// </para>
    /// </summary>
    public static string? ChosenAgainst(
        NotificationPreference settings,
        NotificationChannelKind channel,
        string? ruleKey,
        string categoryKey,
        NotificationPriority priority,
        bool isMandatory)
    {
        ArgumentNullException.ThrowIfNull(settings);

        // "Unsubscribe" first, and for account mail and Critical as well: each of those emails carries the link,
        // so what somebody answers with it has to hold for each of them. Only a mandatory category has none.
        if (channel == NotificationChannelKind.Email && !isMandatory && settings.HasUnsubscribedFrom(categoryKey))
        {
            return SuppressionReasons.Unsubscribed;
        }

        // Then the switches. Skipped entirely for Critical, and for the inbox, which cannot be switched off.
        if (channel == NotificationChannelKind.InApp
            || !NotificationPriorityPolicy.CanBeSuppressedByPreference(priority))
        {
            return null;
        }

        if (settings.DoNotDisturb)
        {
            return SuppressionReasons.DoNotDisturb;
        }

        // Account mail passes the general email switch, which starts off, but not a mute the member
        // chose. See AccountMail.
        var isAccountMail =
            channel == NotificationChannelKind.Email && ruleKey is not null && AccountMail.Covers(ruleKey);

        if (!settings.IsChannelEnabled(channel) && !isAccountMail)
        {
            return SuppressionReasons.ChannelDisabled;
        }

        // A mandatory category ignores a mute. The preference screen renders its switch
        // disabled, and the aggregate refusing it here is what makes that honest rather than
        // cosmetic.
        return isMandatory || settings.CategoryFor(categoryKey).Allows(channel)
            ? null
            : SuppressionReasons.CategoryMuted;
    }

    /// <summary>
    /// The plan for a push that does not go out on its own now. Null for one that does.
    /// <para>
    /// A member who has switched the daily push off has nothing to wait for, however the rule is written: a
    /// preference that a rule could override would not be a preference.
    /// </para>
    /// <para>
    /// <b>One thing, such as a saved search, is pushed at once and then not again for an hour</b> (owner,
    /// 22 Dec 2026). What it finds in that hour waits for the daily push. So does what it finds while the
    /// member sleeps, or each of their searches would send its own the minute their quiet hours end.
    /// </para>
    /// </summary>
    private async Task<ChannelPlan?> HoldAsync(
        NotificationRecipientContext recipient,
        NotificationRule rule,
        NotificationCategory? category,
        NotificationStream? stream,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        const NotificationChannelKind push = NotificationChannelKind.Push;

        var settings = recipient.Settings;
        var wait = settings.NextDigestAfter(now) is { } next ? ChannelPlan.Digest(push, next) : null;

        if (wait is not null && WantsDigest(rule, category, settings, stream))
        {
            return wait;
        }

        if (stream is null)
        {
            return null;
        }

        if (wait is not null && settings.AfterQuietHours(now) > now)
        {
            return wait;
        }

        return await _throttle.TryAcquireStreamAsync(recipient.UserId, push, stream.Key, cancellationToken)
            ? null
            : wait ?? ChannelPlan.Suppress(push, SuppressionReasons.Throttled, now);
    }

    /// <summary>
    /// Whether this push should wait for the daily one.
    /// <para>
    /// Either the rule or the member asking is enough, and the category's default is the tie-break
    /// for a member who has never expressed an opinion. What the member chose for one thing, such as a
    /// saved search, is in its rule, and a setting for the whole category does not outrank that.
    /// </para>
    /// </summary>
    private static bool WantsDigest(
        NotificationRule rule,
        NotificationCategory? category,
        NotificationPreference settings,
        NotificationStream? stream) =>
        rule.Policy == DeliveryPolicy.Digest
        || (stream?.HasOwnTiming != true
            && (settings.CategoryFor(rule.CategoryKey).UseDigest || category?.DigestByDefault == true));
}
