using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Events;

/// <summary>Raised when a member who was asked to take an organization over has answered.</summary>
public sealed record OrganizationOwnershipAnsweredDomainEvent : DomainEvent
{
    public required OrganizationId OrganizationId { get; init; }

    /// <summary>The owner who asked. After a yes, they are its administrator.</summary>
    public required UserId OfferedBy { get; init; }

    public required bool Accepted { get; init; }

    public required DateTimeOffset AnsweredAt { get; init; }
}
