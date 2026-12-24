using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.CommunityLife.V1.Events;

/// <summary>
/// An organization that people can find was edited, and this is how it is now — 24 Dec 2026.
/// <para>
/// <b>All that a card shows, every time.</b> A consumer that keeps a copy of its own writes it again from this, so
/// what is empty here is empty there: a town that was taken out, a logo that was removed.
/// </para>
/// <para>
/// <b>Said only while people can find the organization.</b> What its people write in a draft, or in a page that is
/// private or hidden, is not for anybody else to read yet. Once it can be found,
/// <see cref="OrganizationPublishedIntegrationEvent"/> says how it is then.
/// </para>
/// <para>
/// It does not say that the organization is new, nor that it is back.
/// </para>
/// </summary>
public sealed record OrganizationUpdatedIntegrationEvent : IntegrationEvent
{
    public required Guid OrganizationId { get; init; }

    public required string Name { get; init; }

    /// <summary>The address of its page, which stays the same when it is renamed.</summary>
    public required string Slug { get; init; }

    public required string OrganizationTypeKey { get; init; }

    public string? Summary { get; init; }

    public required string CountryCode { get; init; }

    public string? RegionName { get; init; }

    public string? CityName { get; init; }

    public string? NeighborhoodName { get; init; }

    /// <summary>A B5 asset identifier, never a URL. ADR-005.</summary>
    public Guid? LogoMediaId { get; init; }

    /// <summary>Languages you will be understood in, most prominent first.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>
    /// What the edit was about: property names on the aggregate, such as <c>Name</c>, <c>Location</c> and <c>Logo</c>.
    /// Several things that are edited at once can be said apart, every time with the whole card.
    /// </summary>
    public IReadOnlyList<string> ChangedFields { get; init; } = [];

    public required DateTimeOffset UpdatedAt { get; init; }
}
