using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Housing.V1.Events;

/// <summary>
/// A home was taken off the market and put away, by its landlord or because they closed their account.
/// <para>
/// Added 22 Dec 2026. Archiving was a domain event only, so nothing outside Housing heard of it: an archived home
/// stayed in members' recommendation feeds, and advertising paid for it ran on. Marketplace has had the same
/// contract for its listings from the start.
/// </para>
/// <para>
/// Distinct from <see cref="HousingDeletedIntegrationEvent"/> because an archived home may come back, and because
/// what its landlord earned for listing it is theirs to keep.
/// </para>
/// </summary>
public sealed record HousingArchivedIntegrationEvent : IntegrationEvent
{
    public required Guid ListingId { get; init; }

    public required Guid LandlordId { get; init; }

    public required DateTimeOffset ArchivedAt { get; init; }
}
