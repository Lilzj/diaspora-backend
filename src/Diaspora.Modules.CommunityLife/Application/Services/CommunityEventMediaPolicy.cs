using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>Whoever may read an event sees its pictures, its files and the photos of its speakers.</summary>
public sealed class CommunityEventMediaPolicy : PageMediaPolicy
{
    private readonly ICommunityEventSearch _events;
    private readonly CommunityLifeAuthorizationService _authorization;

    public CommunityEventMediaPolicy(
        ICommunityEventSearch events, CommunityLifeAuthorizationService authorization)
    {
        _events = events;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.Event;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var found = await _events.FindManyAsync(
            [CommunityEventId.From(request.OwnerId)], cancellationToken);

        return found.SingleOrDefault() is { } communityEvent
            && Shows(communityEvent, request.MediaId.Value)
            && (await _authorization.RequireEventReadAsync(communityEvent, cancellationToken)).IsSuccess;
    }

    private static bool Shows(CommunityEvent communityEvent, Guid mediaId) =>
        communityEvent.MediaReferences.Any(media => media.MediaId == mediaId && media.IsOnThePage)
        || communityEvent.Speakers.Any(speaker => speaker.PhotoMediaId == mediaId);
}
