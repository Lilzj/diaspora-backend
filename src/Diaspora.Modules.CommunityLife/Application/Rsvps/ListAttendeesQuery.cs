using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Rsvps;

/// <summary>
/// Who is coming to an event.
/// <para>
/// Shown only where the organizer publishes the guest list, to the organizer always, and to whoever
/// takes attendance while it is being taken. Who is attending a support meeting or a political
/// gathering is not a fact a link should carry.
/// </para>
/// </summary>
[RequireAuthentication(
    "Authentication is all the gate can ask. A guest list is shown where the organizer publishes " +
    "it, to the organizer always, and at the door while it is open, so the decision belongs to the " +
    "event.")]
public sealed record ListAttendeesQuery : IQuery<AttendeePageResponse>
{
    public required Guid EventId { get; init; }

    public IReadOnlyList<string>? Statuses { get; init; }

    public string? Cursor { get; init; }

    public int? Limit { get; init; }
}
