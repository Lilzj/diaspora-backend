using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Catalog;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Application.Mapping;

/// <summary>
/// Turns an event into the shapes the wire and the platform expect.
/// <para>
/// <b>The checked-in count is rendered only to organizers.</b> A live attendance figure at a door is
/// operationally useful to whoever is running the event and is nobody else's business — an event
/// where "seventeen of forty arrived" is public is one where a member can be inferred absent.
/// </para>
/// <para>
/// <b>Verification evidence is never in a media list.</b> It is attached to the same aggregate as
/// the gallery and filtered out here, so a constitution submitted to Trust cannot appear in a
/// public carousel.
/// </para>
/// </summary>
public static class CommunityEventMapper
{
    /// <summary>
    /// An event without those on its bill who wait for their account to be deleted (23 Dec 2026): their entries,
    /// and their names off the programme, which names its speakers in text. The erasure does the same for good,
    /// in <c>CommunityEvent.ForgetMember</c>.
    /// </summary>
    public static EventResponse WithoutLeaving(EventResponse response, IReadOnlyList<UserId> leaving)
    {
        ArgumentNullException.ThrowIfNull(response);

        var going = response.Speakers
            .Where(speaker => leaving.Any(member => member.Value == speaker.MemberUserId))
            .ToList();

        if (going.Count == 0)
        {
            return response;
        }

        var billed = response.Speakers.Except(going).ToList();
        var names = going.Select(speaker => speaker.Name)
            .Except(billed.Select(speaker => speaker.Name), StringComparer.Ordinal)
            .ToHashSet(StringComparer.Ordinal);

        return response with
        {
            Speakers = billed,
            Agenda =
            [
                .. response.Agenda.Select(item => item.SpeakerName is { } name && names.Contains(name)
                    ? item with { SpeakerName = null }
                    : item)
            ]
        };
    }

    public static EventResponse ToResponse(
        CommunityEvent communityEvent,
        EventCategory? category = null,
        string? organizationName = null,
        string? organizationSlug = null,
        bool isOrganizerVerified = false,
        EventRsvp? viewerRsvp = null,
        bool viewerIsOrganizer = false,
        DateTimeOffset? now = null,
        string? cannotRsvpReason = null)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        var moment = now ?? DateTimeOffset.UtcNow;

        return new EventResponse
        {
            EventId = communityEvent.Id.Value,
            Title = communityEvent.Title.Value,
            Slug = communityEvent.Slug.Value,
            CategoryKey = communityEvent.CategoryKey,
            CategoryName = category?.Name,
            Facets = CommunityLifeSharedMapper.SplitFacets(category?.Facets),
            Summary = communityEvent.Description.Summary,
            Description = communityEvent.Description.Body,
            OrganizationId = communityEvent.OrganizationId?.Value,
            OrganizationName = organizationName,
            OrganizationSlug = organizationSlug,
            CommunityId = communityEvent.CommunityId,
            OrganizerUserId = communityEvent.OrganizerUserId.Value,
            HostName = communityEvent.HostName,
            IsOrganizerVerified = isOrganizerVerified,
            Schedule = new EventScheduleResponse
            {
                StartsAt = communityEvent.Schedule.StartsAt,
                EndsAt = communityEvent.Schedule.EndsAt,
                TimeZoneId = communityEvent.Schedule.TimeZoneId,
                RegistrationDeadline = communityEvent.Schedule.RegistrationDeadline,
                CheckInOpensAt = communityEvent.Schedule.CheckInOpensAt
            },
            AttendanceMode = communityEvent.AttendanceMode.ToString(),
            Location = CommunityLifeSharedMapper.ToResponse(
                communityEvent.Location, communityEvent.Venue.Latitude, communityEvent.Venue.Longitude),
            Venue = new EventVenueResponse
            {
                Name = communityEvent.Venue.Name,
                AddressLine1 = communityEvent.Venue.AddressLine1,
                AddressLine2 = communityEvent.Venue.AddressLine2,
                Landmark = communityEvent.Venue.Landmark,
                PostalCode = communityEvent.Venue.PostalCode,
                Latitude = communityEvent.Venue.Latitude,
                Longitude = communityEvent.Venue.Longitude,
                OnlineUrl = communityEvent.Venue.OnlineUrl
            },
            Capacity = ToResponse(communityEvent, viewerIsOrganizer),
            Contact = CommunityLifeSharedMapper.ToResponse(communityEvent.Contact),
            Agenda =
            [
                .. communityEvent.AgendaItems.Select(item => new AgendaItemResponse
                {
                    Id = item.Id,
                    Title = item.Title,
                    Description = item.Description,
                    StartOffsetMinutes = item.StartOffsetMinutes,
                    StartsAt = item.StartsAt(communityEvent.Schedule.StartsAt),
                    DurationMinutes = item.DurationMinutes,
                    SpeakerName = item.SpeakerName,
                    Order = item.Order
                })
            ],
            Speakers =
            [
                .. communityEvent.Speakers.Select(speaker => new EventSpeakerResponse
                {
                    Id = speaker.Id,
                    Name = speaker.Name,
                    Title = speaker.Title,
                    Organization = speaker.Organization,
                    Biography = speaker.Biography,
                    PhotoMediaId = speaker.PhotoMediaId,
                    MemberUserId = speaker.MemberUserId,
                    Order = speaker.Order
                })
            ],
            Media =
            [
                .. communityEvent.MediaReferences
                    .Where(media => media.IsOnThePage)
                    .Select(media => new MediaReferenceResponse
                    {
                        MediaId = media.MediaId,
                        Role = media.Role.ToString(),
                        Order = media.Order,
                        Caption = media.Caption
                    })
            ],
            Guides =
            [
                .. communityEvent.GuideReferences.Select(guide => new GuideReferenceResponse
                {
                    GuideId = guide.GuideId,
                    Title = guide.Title,
                    Slug = guide.Slug
                })
            ],
            Providers =
            [
                .. communityEvent.ProviderReferences.Select(provider =>
                    new ProviderReferenceResponse
                    {
                        ProviderId = provider.ProviderId,
                        ProviderName = provider.ProviderName,
                        Role = provider.Role
                    })
            ],
            LinkedResources =
            [
                .. communityEvent.LinkedResources.Select(resource =>
                    new LinkedResourceResponse
                    {
                        ResourceType = resource.ResourceType.ToString(),
                        ResourceId = resource.ResourceId == Guid.Empty
                            ? null
                            : resource.ResourceId,
                        Label = resource.Label,
                        Url = resource.Url,
                        Order = resource.Order
                    })
            ],
            CoverMediaId = communityEvent.CoverImage?.MediaId,
            Status = communityEvent.Status.ToString(),
            Visibility = communityEvent.Visibility.ToString(),
            ModerationState = communityEvent.ModerationState.ToString(),
            RequiresRsvp = communityEvent.RequiresRsvp,
            AcceptsRsvp = cannotRsvpReason is null && communityEvent.AcceptsRsvpAt(moment),
            CannotRsvpReason = cannotRsvpReason,
            AcceptsCheckIn = communityEvent.AcceptsCheckInAt(moment),
            IsAttendeeListPublic = communityEvent.IsAttendeeListPublic,
            IsFree = communityEvent.Audience.IsFree,
            EntryPrice = communityEvent.Audience.EntryPrice,
            EntryCurrency = communityEvent.Audience.EntryCurrency,
            IsFamilyFriendly = communityEvent.Audience.IsFamilyFriendly,
            IsChildFriendly = communityEvent.Audience.IsChildFriendly,
            IsStudentFocused = communityEvent.Audience.IsStudentFocused,
            DressCode = communityEvent.Audience.DressCode,
            AccessibilityNotes = communityEvent.Audience.AccessibilityNotes,
            IsFeatured = communityEvent.IsFeatured,
            CancellationReason = communityEvent.CancellationReason,
            ViewerRsvpStatus = viewerRsvp?.Status.ToString(),
            ViewerRsvpId = viewerRsvp?.Id.Value,
            ViewCount = communityEvent.Engagement.ViewCount,
            Revision = communityEvent.Revision,
            PublishedAt = communityEvent.PublishedAt,
            CreatedAt = communityEvent.CreatedAt,
            SeriesId = communityEvent.SeriesId?.Value,
            SeriesSequence = communityEvent.SeriesSequence,

            // Null on a one-off occasion rather than "Scheduled", because a single event has no
            // occurrence status to have and reporting one would invite a client to render "this
            // date is on as planned" beside something that was never part of a pattern.
            OccurrenceStatus = communityEvent.IsOccurrence
                ? OccurrenceStatusProjection.For(communityEvent).ToString()
                : null,
            OriginalStartsAt = communityEvent.OriginalStartsAt
        };
    }

    /// <summary>The counts. The checked-in figure is organizers only — see the class summary.</summary>
    public static EventCapacityResponse ToResponse(
        CommunityEvent communityEvent, bool viewerIsOrganizer)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return new EventCapacityResponse
        {
            Maximum = communityEvent.Capacity.Maximum,
            GoingCount = communityEvent.Capacity.GoingCount,
            InterestedCount = communityEvent.Capacity.InterestedCount,
            WaitlistCount = communityEvent.Capacity.WaitlistCount,
            CheckedInCount = viewerIsOrganizer ? communityEvent.Capacity.CheckedInCount : null,
            RemainingPlaces = communityEvent.Capacity.RemainingPlaces,
            IsFull = communityEvent.Capacity.IsFull
        };
    }

    public static EventSummaryResponse ToSummary(
        CommunityEvent communityEvent,
        string? organizationName = null,
        bool isOrganizerVerified = false,
        double? distanceKm = null,
        string? viewerRsvpStatus = null)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return new EventSummaryResponse
        {
            EventId = communityEvent.Id.Value,
            Title = communityEvent.Title.Value,
            Slug = communityEvent.Slug.Value,
            CategoryKey = communityEvent.CategoryKey,
            Summary = communityEvent.Description.Summary,
            OrganizationId = communityEvent.OrganizationId?.Value,
            OrganizationName = organizationName,
            CommunityId = communityEvent.CommunityId,
            StartsAt = communityEvent.Schedule.StartsAt,
            EndsAt = communityEvent.Schedule.EndsAt,
            TimeZoneId = communityEvent.Schedule.TimeZoneId,
            AttendanceMode = communityEvent.AttendanceMode.ToString(),
            VenueName = communityEvent.Venue.Name,
            Location = CommunityLifeSharedMapper.ToResponse(
                communityEvent.Location, communityEvent.Venue.Latitude, communityEvent.Venue.Longitude),
            CoverMediaId = communityEvent.CoverImage?.MediaId,
            IsFree = communityEvent.Audience.IsFree,
            EntryPrice = communityEvent.Audience.EntryPrice,
            EntryCurrency = communityEvent.Audience.EntryCurrency,
            IsFamilyFriendly = communityEvent.Audience.IsFamilyFriendly,
            IsFeatured = communityEvent.IsFeatured,
            IsOrganizerVerified = isOrganizerVerified,
            GoingCount = communityEvent.Capacity.GoingCount,
            RemainingPlaces = communityEvent.Capacity.RemainingPlaces,
            Status = communityEvent.Status.ToString(),
            DistanceKm = distanceKm,
            ViewerRsvpStatus = viewerRsvpStatus,
            SeriesId = communityEvent.SeriesId?.Value,
            IsRecurring = communityEvent.IsOccurrence
        };
    }

    /// <summary>The published contract other modules consume. Flat primitives, and no attendee.</summary>
    public static EventSummary ToPublished(
        CommunityEvent communityEvent,
        string? organizationName = null,
        bool isOrganizerVerified = false)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return new EventSummary
        {
            EventId = communityEvent.Id.Value,
            Title = communityEvent.Title.Value,
            Slug = communityEvent.Slug.Value,
            CategoryKey = communityEvent.CategoryKey,
            Summary = communityEvent.Description.Summary,
            OrganizationId = communityEvent.OrganizationId?.Value,
            OrganizationName = organizationName,
            OrganizerUserId = communityEvent.OrganizerUserId.Value,
            StartsAt = communityEvent.Schedule.StartsAt,
            EndsAt = communityEvent.Schedule.EndsAt,
            TimeZoneId = communityEvent.Schedule.TimeZoneId,
            CountryCode = communityEvent.Location.CountryCode,
            CityName = communityEvent.Location.CityName,
            VenueName = communityEvent.Venue.Name,
            NeighborhoodAreaId = communityEvent.Location.NeighborhoodAreaId,
            Latitude = communityEvent.Venue.Latitude,
            Longitude = communityEvent.Venue.Longitude,
            CoverMediaId = communityEvent.CoverImage?.MediaId,
            IsFree = communityEvent.Audience.IsFree,
            IsFamilyFriendly = communityEvent.Audience.IsFamilyFriendly,
            IsFeatured = communityEvent.IsFeatured,
            IsOrganizerVerified = isOrganizerVerified,
            GoingCount = communityEvent.Capacity.GoingCount,
            RemainingPlaces = communityEvent.Capacity.RemainingPlaces,
            Status = communityEvent.Status.ToString(),
            AttendanceMode = communityEvent.AttendanceMode.ToString()
        };
    }

    /// <param name="waitlistPosition">
    /// Where in the queue a waitlisted response sits. Supplied by the caller rather than derived
    /// here: it is a fact about every other response to the event, and a mapper has no repository.
    /// </param>
    /// <param name="seriesId">
    /// The repeating event the response's date belongs to. Supplied for the same reason — the RSVP
    /// aggregate deliberately holds no reference to a series, because a response is to a date.
    /// </param>
    public static RsvpResponse ToResponse(
        EventRsvp rsvp, int? waitlistPosition = null, Guid? seriesId = null)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        return new RsvpResponse
        {
            WaitlistPosition = rsvp.Status == RsvpStatus.Waitlisted ? waitlistPosition : null,
            SeriesId = seriesId,
            RsvpId = rsvp.Id.Value,
            EventId = rsvp.EventId.Value,
            OrganizationId = rsvp.OrganizationId?.Value,
            AttendeeUserId = rsvp.AttendeeUserId.Value,
            Status = rsvp.Status.ToString(),
            PartySize = rsvp.PartySize,
            Note = rsvp.Note,
            DeclineReason = rsvp.DeclineReason.ToString(),
            RespondedAt = rsvp.RespondedAt,
            CheckedInAt = rsvp.CheckedInAt,
            CheckInMethod = rsvp.CheckInMethod?.ToString(),
            Revision = rsvp.Revision
        };
    }

    /// <summary>
    /// An attendee as whoever organizes the event reads them, with the note they wrote.
    /// <para>
    /// <b>For organizers only, and no permission on the endpoint sees to that.</b> The same list
    /// answers whoever is taking attendance, who is given <see cref="ToDoorAttendee"/>, and once an
    /// organizer opens it anybody signed in who can open the event, who is given
    /// <see cref="ToPublicAttendee"/>.
    /// </para>
    /// </summary>
    public static AttendeeResponse ToAttendee(EventRsvp rsvp, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        return new AttendeeResponse
        {
            RsvpId = rsvp.Id.Value,
            AttendeeUserId = rsvp.AttendeeUserId.Value,
            DisplayName = displayName,
            Status = rsvp.Status.ToString(),
            PartySize = rsvp.PartySize,
            Note = rsvp.Note,
            RespondedAt = rsvp.RespondedAt,
            CheckedInAt = rsvp.CheckedInAt
        };
    }

    /// <summary>
    /// An attendee as whoever is taking attendance reads them: whether they have arrived, and how many
    /// to expect with them. Not the note, which was written for the organizer.
    /// </summary>
    public static AttendeeResponse ToDoorAttendee(EventRsvp rsvp, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        return new AttendeeResponse
        {
            RsvpId = rsvp.Id.Value,
            AttendeeUserId = rsvp.AttendeeUserId.Value,
            DisplayName = displayName,
            Status = rsvp.Status.ToString(),
            PartySize = rsvp.PartySize,
            RespondedAt = rsvp.CreatedAt,
            CheckedInAt = rsvp.CheckedInAt
        };
    }

    /// <summary>
    /// An attendee as everybody else reads them, on a list its organizer has opened: that they are
    /// going.
    /// <para>
    /// <b>It lists what they are given, not what is kept back</b>, so a field added to the response
    /// later stays with the organizers until somebody decides otherwise. What a person wrote, how many
    /// they are bringing, and whether they came are between them and the organizer.
    /// </para>
    /// </summary>
    public static AttendeeResponse ToPublicAttendee(EventRsvp rsvp, string? displayName = null)
    {
        ArgumentNullException.ThrowIfNull(rsvp);

        return new AttendeeResponse
        {
            RsvpId = rsvp.Id.Value,
            AttendeeUserId = rsvp.AttendeeUserId.Value,
            DisplayName = displayName,

            // The same for all of them. Their own status would say who has arrived, and afterwards who
            // did not come.
            Status = nameof(RsvpStatus.Going),

            // When they first answered. The contract requires a time here, and RespondedAt would give
            // the arrival away: a check-in moves it to the moment they came in.
            RespondedAt = rsvp.CreatedAt
        };
    }
}
