using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Notifications.Extensibility.Digests;

/// <summary>What to summarise, for whom, over what.</summary>
public sealed record DigestRequest
{
    public required UserId RecipientUserId { get; init; }

    public required DigestFrequency Frequency { get; init; }

    public required DateTimeOffset WindowStart { get; init; }

    public required DateTimeOffset WindowEnd { get; init; }

    /// <summary>Restricts the digest to one subject area. Null covers everything.</summary>
    public string? CategoryKey { get; init; }

    /// <summary>Tags a country digest. Carried through to the published event; never filters.</summary>
    public string? CountryCode { get; init; }

    /// <summary>The language to assemble in. Falls back to the member's preference.</summary>
    public string? Language { get; init; }

    /// <summary>
    /// The messages it is made of. Null collects everything that was put aside for a digest in the window.
    /// <para>
    /// The daily push names them, because it has just decided about each one.
    /// </para>
    /// </summary>
    public IReadOnlyList<Notification>? Messages { get; init; }
}
