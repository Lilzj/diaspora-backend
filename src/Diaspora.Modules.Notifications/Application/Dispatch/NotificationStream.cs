namespace Diaspora.Modules.Notifications.Application.Dispatch;

/// <summary>
/// One thing a member hears about at once, but at most once an hour: what one of their saved searches, or an
/// automation of theirs that looks for something, finds.
/// <para>
/// What follows within the hour is in the inbox, and waits for their daily push. This limits a Normal or a
/// Low message only. One of a higher priority never waits.
/// </para>
/// </summary>
/// <param name="Key">Every message with the same key is about the same thing.</param>
/// <param name="HasOwnTiming">
/// Whether the member chose how soon they hear about this one thing, and its rule says what they chose.
/// Then a digest setting for the whole category does not hold it back.
/// </param>
public sealed record NotificationStream(string Key, bool HasOwnTiming = false);
