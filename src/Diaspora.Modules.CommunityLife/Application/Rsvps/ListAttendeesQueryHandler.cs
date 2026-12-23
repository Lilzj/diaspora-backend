using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Rsvps;

/// <summary>
/// Who is coming to an event.
/// <para>
/// <b>Closed unless the organizer opened it.</b> Who is attending a support meeting, a legal advice
/// session or a political gathering is among the most consequential facts this module holds about a
/// person, and an event page is a link anybody can forward. The organizer sees it either way. So does
/// whoever takes attendance, while it is being taken: they cannot tick off people they cannot see.
/// </para>
/// <para>
/// <b>Everybody else is told only who is coming.</b> Who has arrived says who has not turned up, and
/// how many somebody is bringing says who is coming alone. Both are between the attendee and the
/// organizer, and so are a withdrawal and the note each person wrote.
/// </para>
/// </summary>
public sealed class ListAttendeesQueryHandler
    : IQueryHandler<ListAttendeesQuery, AttendeePageResponse>
{
    private readonly ICommunityEventRepository _events;
    private readonly IEventRsvpSearch _rsvps;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IMemberProfileService _members;
    private readonly ILeavingMembers _leaving;
    private readonly IClock _clock;

    public ListAttendeesQueryHandler(
        ICommunityEventRepository events,
        IEventRsvpSearch rsvps,
        CommunityLifeAuthorizationService authorization,
        IMemberProfileService members,
        ILeavingMembers leaving,
        IClock clock)
    {
        _events = events;
        _rsvps = rsvps;
        _authorization = authorization;
        _members = members;
        _leaving = leaving;
        _clock = clock;
    }

    public async Task<Result<AttendeePageResponse>> Handle(
        ListAttendeesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var eventId = CommunityEventId.From(query.EventId);

        var communityEvent = await _events.GetAsync(eventId, cancellationToken);

        if (communityEvent is null)
        {
            return Result.Failure<AttendeePageResponse>(CommunityLifeErrors.EventNotFound);
        }

        var readable = await _authorization.RequireEventReadAsync(
            communityEvent, cancellationToken);

        if (readable.IsFailure)
        {
            return Result.Failure<AttendeePageResponse>(readable.Error);
        }

        var audience = await AudienceAsync(communityEvent, cancellationToken);

        if (audience == Audience.Public && !communityEvent.IsAttendeeListPublic)
        {
            return Result.Failure<AttendeePageResponse>(
                CommunityLifeErrors.AttendeeListPrivate);
        }

        var page = await _rsvps.SearchAsync(
            new RsvpQueryFilter
            {
                EventId = eventId,
                Statuses = ResolveStatuses(query, audience),

                // Whoever runs the event still sees the place that is held; it is theirs to fill.
                Without = audience == Audience.Public ? await _leaving.ListAsync(cancellationToken) : [],
                Cursor = query.Cursor,
                Limit = Math.Clamp(query.Limit ?? 20, 1, CommunityLifeLimits.MaxPageSize)
            },
            cancellationToken);

        // **The list had no names on it.** An attendee came back as an identifier, a status and a
        // party size, so an organizer checking people in at a door was reading rows of nothing.
        // One call for the page, through the same member port that named the people in a
        // conversation — not one lookup per row.
        var names = await _members.ResolveAsync(
            [.. page.Items.Select(rsvp => rsvp.AttendeeUserId)], cancellationToken);

        return Result.Success(new AttendeePageResponse
        {
            Items =
            [
                .. page.Items.Select(rsvp =>
                {
                    var name = names.GetValueOrDefault(rsvp.AttendeeUserId.Value)?.DisplayName;

                    return audience switch
                    {
                        Audience.Organizer => CommunityEventMapper.ToAttendee(rsvp, name),
                        Audience.Door => CommunityEventMapper.ToDoorAttendee(rsvp, name),
                        _ => CommunityEventMapper.ToPublicAttendee(rsvp, name)
                    };
                })
            ],
            NextCursor = page.NextCursor,
            HasMore = page.HasMore,
            GoingCount = communityEvent.Capacity.GoingCount,
            RemainingPlaces = communityEvent.Capacity.RemainingPlaces,

            // The platform's own answer about the door, so a screen renders a decision rather
            // than reimplementing the rule behind it.
            AcceptsCheckIn = communityEvent.Schedule.AcceptsCheckInAt(_clock.UtcNow),
            CheckInOpensAt =
                communityEvent.Schedule.CheckInOpensAt
                ?? communityEvent.Schedule.StartsAt.AddHours(-1)
        });
    }

    /// <summary>Who a list is being drawn up for. The one told least comes first, so it is the default.</summary>
    private enum Audience
    {
        /// <summary>Anybody who can open the event, once its organizer has opened the list.</summary>
        Public,

        /// <summary>Whoever may take attendance, for as long as it is being taken.</summary>
        Door,

        /// <summary>Whoever runs the event.</summary>
        Organizer
    }

    /// <summary>
    /// Who this caller is to the event.
    /// <para>
    /// <b>Both checks are ones that staff never pass, deliberately.</b> A management read would let them
    /// in, and who is coming to a private list is not theirs to look up. See the authorization service.
    /// </para>
    /// <para>
    /// A volunteer is the door only while the event accepts check-ins. Before that and afterwards they
    /// have nobody to tick off, and are told what anybody else is.
    /// </para>
    /// </summary>
    private async Task<Audience> AudienceAsync(
        CommunityEvent communityEvent, CancellationToken cancellationToken)
    {
        var organizer = await _authorization.RequireEventWriteAsync(
            communityEvent, cancellationToken);

        if (organizer.IsSuccess)
        {
            return Audience.Organizer;
        }

        if (!communityEvent.AcceptsCheckInAt(_clock.UtcNow))
        {
            return Audience.Public;
        }

        var door = await _authorization.RequireCheckInAsync(communityEvent, cancellationToken);

        return door.IsSuccess ? Audience.Door : Audience.Public;
    }

    /// <summary>
    /// The statuses this caller may see, whatever they asked for.
    /// <para>
    /// Narrowed rather than refused, so a client that sends the organizer's filter gets an answer
    /// instead of an error it cannot act on.
    /// </para>
    /// <para>
    /// <b>The public list is the same people however it is asked for</b>: everybody who said they were
    /// coming and has not withdrawn. A filter for whoever is checked in would name them by leaving the
    /// others out, so it is not applied. And whoever did not come stays on it, because dropping them
    /// once the event is settled would name them just as well.
    /// </para>
    /// </summary>
    private static List<RsvpStatus> ResolveStatuses(ListAttendeesQuery query, Audience audience)
    {
        List<RsvpStatus> visible = audience == Audience.Organizer
            ?
            [
                RsvpStatus.Going,
                RsvpStatus.Interested,
                RsvpStatus.Waitlisted,
                RsvpStatus.CheckedIn,
                RsvpStatus.Attended,
                RsvpStatus.Cancelled,
                RsvpStatus.NoShow
            ]
            : [RsvpStatus.Going, RsvpStatus.CheckedIn, RsvpStatus.Attended, RsvpStatus.NoShow];

        if (audience == Audience.Public || query.Statuses is not { Count: > 0 })
        {
            return visible;
        }

        var asked = query.Statuses
            .Select(CommunityLifeSharedMapper.ParseEnum<RsvpStatus>)
            .OfType<RsvpStatus>()
            .Where(visible.Contains)
            .Distinct()
            .ToList();

        return asked.Count == 0 ? visible : asked;
    }
}
