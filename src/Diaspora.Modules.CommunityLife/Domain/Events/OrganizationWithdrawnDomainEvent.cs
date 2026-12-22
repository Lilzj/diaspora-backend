using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Events;

/// <summary>
/// Raised when the administrators of a live organization stop letting people find it: they made it private
/// or unlisted.
/// <para>
/// The other half of <see cref="OrganizationPublishedDomainEvent"/>, and separate from
/// <see cref="OrganizationStatusChangedDomainEvent"/> because its status has not changed. It is still
/// published, for its members.
/// </para>
/// </summary>
public sealed record OrganizationWithdrawnDomainEvent : DomainEvent
{
    public required OrganizationId OrganizationId { get; init; }

    public required OrganizationVisibility CurrentVisibility { get; init; }

    public required DateTimeOffset WithdrawnAt { get; init; }
}
