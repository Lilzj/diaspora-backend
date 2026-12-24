using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Housing.Domain.Events;

/// <summary>
/// Raised when a home that is let is put back on the market: its units are free again.
/// <para>
/// An event and not a change to the counts. The database settles those, by a statement of its own that is final the
/// moment it runs outside a transaction. Handled inside the save that publishes the home, either both happen or
/// neither does.
/// </para>
/// </summary>
public sealed record HousingUnitsVacatedDomainEvent : DomainEvent
{
    public required HousingListingId ListingId { get; init; }

    public required int Units { get; init; }

    public required DateTimeOffset VacatedAt { get; init; }
}
