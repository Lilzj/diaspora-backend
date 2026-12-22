using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Events;

/// <summary>
/// Raised on every membership transition.
/// <para>
/// One event for the whole journey rather than one per state, and the relay decides which
/// transitions become published facts. A join and a departure are. A request, a refusal and an
/// invitation are between a person and an organization: each becomes a notice to whoever it
/// concerns, and no other module hears of it.
/// </para>
/// </summary>
public sealed record OrganizationMembershipStatusChangedDomainEvent : DomainEvent
{
    public required OrganizationMembershipId MembershipId { get; init; }

    public required OrganizationId OrganizationId { get; init; }

    public required UserId MemberUserId { get; init; }

    public required MembershipStatus PreviousStatus { get; init; }

    public required MembershipStatus CurrentStatus { get; init; }

    public required MembershipRole Role { get; init; }

    public UserId? ChangedBy { get; init; }

    public string? Reason { get; init; }

    /// <summary>
    /// Whether whoever wrote <see cref="Reason"/> knew that the member would be given it. False keeps it
    /// as the organization's own record.
    /// </summary>
    public bool IsReasonShared { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}
