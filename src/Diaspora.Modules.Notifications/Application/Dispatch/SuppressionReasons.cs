namespace Diaspora.Modules.Notifications.Application.Dispatch;

/// <summary>
/// Why a channel was not used, as stable machine codes.
/// <para>
/// Recorded on the delivery row and read by an operator answering "why did they not get it". The
/// distinctions are the ones that change the answer a member deserves: <see cref="ChannelDisabled"/>
/// and <see cref="CategoryMuted"/> are both the member's own choice and are fixed on different
/// screens; <see cref="DoNotDisturb"/> is temporary; <see cref="Throttled"/> is the platform
/// protecting them from a thread they are subscribed to; <see cref="NoEndpoint"/> is nobody's fault.
/// </para>
/// <para>
/// Two are given to a push that was waiting for the daily or weekly one: <see cref="DigestDisabled"/>
/// when the member switched that off first, and <see cref="NoLongerNew"/> when they had already read or
/// filed the message, or it had expired.
/// </para>
/// </summary>
public static class SuppressionReasons
{
    public const string ChannelDisabled = "ChannelDisabled";
    public const string CategoryMuted = "CategoryMuted";
    public const string DoNotDisturb = "DoNotDisturb";
    public const string Throttled = "Throttled";
    public const string RulePolicy = "RulePolicy";
    public const string SilentPriority = "SilentPriority";
    public const string NoEndpoint = "NoEndpoint";
    public const string ChannelNotConfigured = "ChannelNotConfigured";
    public const string DigestDisabled = "DigestDisabled";
    public const string NoLongerNew = "NoLongerNew";

    /// <summary>What it was going to remind them of is not happening, or not at that time (22 Dec 2026).</summary>
    public const string CalledOff = "CalledOff";

    /// <summary>They stopped every email of this kind with the link in one (23 Dec 2026).</summary>
    public const string Unsubscribed = "Unsubscribed";

    /// <summary>They have asked for their account to be deleted, and have not signed in since (23 Dec 2026).</summary>
    public const string AccountLeaving = "AccountLeaving";
}
