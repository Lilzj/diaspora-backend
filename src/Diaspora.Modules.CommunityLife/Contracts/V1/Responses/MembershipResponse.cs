namespace Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

/// <summary>One member's standing in one organization.</summary>
public sealed record MembershipResponse
{
    public required Guid MembershipId { get; init; }

    public required Guid OrganizationId { get; init; }

    public required Guid MemberUserId { get; init; }

    /// <summary>
    /// What to call them, on an organization's member list as its administrators read it.
    /// <para>
    /// Added 22 Dec 2026. An administrator deciding who may join was given an identifier and nothing
    /// to call the person by. Null in every other answer, to every other reader of that list, and for
    /// a member who cannot be named, which a caller shows as absent rather than as somebody called
    /// "Unknown".
    /// </para>
    /// </summary>
    public string? DisplayName { get; init; }

    public required string Status { get; init; }

    public required string Role { get; init; }

    /// <summary>
    /// What they wrote when they asked to join, or what the inviter wrote to them. Read by whoever
    /// decides, and cleared once the membership ends. Null to the organization's other members.
    /// </summary>
    public string? RequestMessage { get; init; }

    public required DateTimeOffset RequestedAt { get; init; }

    public DateTimeOffset? JoinedAt { get; init; }

    public DateTimeOffset? EndedAt { get; init; }

    /// <summary>
    /// When it lapses if not renewed. Null on nearly every membership, and to the organization's other
    /// members.
    /// </summary>
    public DateTimeOffset? RenewsAt { get; init; }

    /// <summary>
    /// Events attended under this organization. What a volunteer roster sorts by, so it is null to the
    /// organization's other members: a zero would say that somebody never turned up.
    /// </summary>
    public int? AttendedEventCount { get; init; }

    public required int Revision { get; init; }
}
