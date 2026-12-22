using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Domain.Notifications;

/// <summary>What waits for a member's daily or weekly push.</summary>
public interface IHeldNotifications
{
    /// <summary>The members who have something waiting whose time has come.</summary>
    Task<IReadOnlyList<UserId>> ListRecipientsDueAsync(
        DateTimeOffset asOf, int limit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Everything that waits for one member, newest first.
    /// <para>
    /// Due or not. What arrived a minute after eight is news at five past, when the push goes out, and
    /// would otherwise be the whole of tomorrow's. Tracked, because the caller moves it on.
    /// </para>
    /// </summary>
    Task<IReadOnlyList<Notification>> ListHeldAsync(
        UserId recipientUserId, int limit, CancellationToken cancellationToken = default);
}
