using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Events;

/// <summary>Raised when an owner asks a member to take an organization over.</summary>
public sealed record OrganizationOwnershipOfferedDomainEvent : DomainEvent
{
    public required OrganizationId OrganizationId { get; init; }

    public required UserId OfferedTo { get; init; }

    public required DateTimeOffset OfferedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }
}
