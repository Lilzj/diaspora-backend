using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Domain.Policies;

/// <summary>
/// What an event's organization means for whoever would sign up (2 Jan 2027).
/// <para>
/// <b>Nobody signs up while it is away</b>, and it starts again when the organization comes back. Whoever is coming
/// keeps the place and can give it up, and a place that is given up still goes to whoever waits for one: otherwise the
/// first newcomer would get it once the organization is back.
/// </para>
/// </summary>
public static class EventHostPolicy
{
    /// <summary>Why nobody signs up for now, or null when the organization does not stand in the way.</summary>
    /// <param name="host">The organization as it was found. One that is deleted is not found.</param>
    public static Error? WhyNoSignUps(CommunityEvent communityEvent, Organization? host)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return communityEvent.OrganizationId is not null && host is not { IsAway: false }
            ? CommunityLifeErrors.NoSignUpsForNow
            : null;
    }

    /// <summary>The same for a page: only while the event itself takes answers, because its own reasons come first.</summary>
    public static string? WhyNoSignUpsAt(CommunityEvent communityEvent, Organization? host, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(communityEvent);

        return communityEvent.AcceptsRsvpAt(now) ? WhyNoSignUps(communityEvent, host)?.Description : null;
    }
}
