using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Housing.Domain.Events;

/// <summary>
/// Raised when Trust's decision has been applied to a landlord or a property.
/// <para>
/// The distinction matters: this event reports that Housing has caught up with Trust, not that
/// Housing decided anything. The one change that is not Trust's is a landlord's own: a new name takes
/// the badge off until somebody has read it (24 Dec 2026).
/// </para>
/// </summary>
public sealed record HousingVerificationChangedDomainEvent : DomainEvent
{
    public required LandlordProfileId LandlordId { get; init; }

    public HousingListingId? ListingId { get; init; }

    public required HousingVerificationState PreviousState { get; init; }

    public required HousingVerificationState CurrentState { get; init; }

    public Guid? VerificationId { get; init; }

    /// <summary>Trust's badge, verbatim. Housing never invents one.</summary>
    public string? Badge { get; init; }

    public string? Reason { get; init; }

    public required DateTimeOffset ChangedAt { get; init; }
}
