using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Infrastructure.Promotion;

/// <summary>
/// An event, as a promotion of it sees it (1 Jan 2027). Whoever organises it promotes it, for the organisation behind it
/// as well, until it has taken place or is called off.
/// </summary>
public sealed class CommunityEventPromotionSource : IPromotableSubjectSource
{
    private readonly ICommunityEventRepository _events;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IClock _clock;

    public CommunityEventPromotionSource(
        ICommunityEventRepository events, CommunityLifeAuthorizationService authorization, IClock clock)
    {
        _events = events;
        _authorization = authorization;
        _clock = clock;
    }

    public string SubjectType => PromotableSubjectTypes.Event;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default) =>
        await _events.GetAsync(CommunityEventId.From(subjectId), cancellationToken) is { } communityEvent
            ? new PromotableSubject(
                await _authorization.IsOrganizedByAsync(communityEvent, UserId.From(memberId), cancellationToken),
                StandingOf(communityEvent))
            : null;

    private PromotableStanding StandingOf(CommunityEvent communityEvent) =>
        communityEvent.Status is EventStatus.Completed or EventStatus.Cancelled or EventStatus.Archived
            || communityEvent.Schedule.HasEnded(_clock.UtcNow)
            ? PromotableStanding.Over
            : communityEvent.IsDiscoverable ? PromotableStanding.Live : PromotableStanding.NotLive;
}
