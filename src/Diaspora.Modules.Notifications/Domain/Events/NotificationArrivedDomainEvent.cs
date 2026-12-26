using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Notifications.Domain.Events;

/// <summary>
/// A member has a message: from the moment it is written, or, for one that was scheduled, from the moment it was
/// written for (25 Dec 2026).
/// <para>
/// Internal. The inbox counters are settled from it in the same unit of work, which is what keeps the badge and
/// the inbox atomic.
/// </para>
/// </summary>
public sealed record NotificationArrivedDomainEvent : DomainEvent
{
    public required NotificationId NotificationId { get; init; }

    public required UserId RecipientUserId { get; init; }

    public required string CategoryKey { get; init; }

    public required DateTimeOffset ArrivedAt { get; init; }
}
