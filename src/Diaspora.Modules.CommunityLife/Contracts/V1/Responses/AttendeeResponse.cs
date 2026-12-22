namespace Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

/// <summary>
/// Somebody on an event's guest list. Whoever organizes the event is given all of it. Whoever is
/// taking attendance is given everything but the note. Other people, on a list the organizer has
/// opened, are given who is going.
/// </summary>
public sealed record AttendeeResponse
{
    public required Guid RsvpId { get; init; }

    public required Guid AttendeeUserId { get; init; }

    /// <summary>
    /// What to call them.
    /// <para>
    /// <b>The list had no names on it.</b> An attendee came back as an identifier, a status and a
    /// party size, so an organizer checking people in at a door was reading rows of nothing —
    /// and the screen that renders this could only show blanks.
    /// </para>
    /// <para>
    /// Resolved through the kernel's member port, the same one that named the people in a
    /// conversation. Null when the member cannot be resolved, which a caller should render as
    /// absent rather than as somebody called "Unknown".
    /// </para>
    /// </summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// Where their response stands. Always <c>Going</c> to other people, because who has arrived says
    /// who has not.
    /// </summary>
    public required string Status { get; init; }

    /// <summary>
    /// How many are coming, themselves included. Null to other people, because it says who is coming
    /// alone.
    /// </summary>
    public int? PartySize { get; init; }

    /// <summary>What they told the organizer. Visible to organizers only, and null to everybody else.</summary>
    public string? Note { get; init; }

    /// <summary>
    /// When they last answered or, once they have been checked in, when they arrived. Everybody but an
    /// organizer is given when they first answered.
    /// </summary>
    public required DateTimeOffset RespondedAt { get; init; }

    /// <summary>When they arrived. Visible to organizers and at the door, and null to other people.</summary>
    public DateTimeOffset? CheckedInAt { get; init; }
}
