using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Events;

/// <summary>
/// Changes how many places an event has.
/// <para>
/// <b>The people waiting get the new places in the same save</b> (25 Dec 2026), from
/// <see cref="WaitlistPromotionService"/>, as they do when somebody withdraws. This used to leave the room
/// to a later withdrawal, and an organiser who found a bigger hall kept a queue beside empty chairs.
/// </para>
/// </summary>
public sealed class SetEventCapacityCommandHandler
    : ICommandHandler<SetEventCapacityCommand, EventResponse>
{
    private readonly ICommunityEventRepository _events;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly WaitlistPromotionService _waitlist;
    private readonly CommunityEventReadContext _read;
    private readonly IClock _clock;

    public SetEventCapacityCommandHandler(
        ICommunityEventRepository events,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        WaitlistPromotionService waitlist,
        CommunityEventReadContext read,
        IClock clock)
    {
        _events = events;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _waitlist = waitlist;
        _read = read;
        _clock = clock;
    }

    public async Task<Result<EventResponse>> Handle(
        SetEventCapacityCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var communityEvent = await _events.GetAsync(
            CommunityEventId.From(command.EventId), cancellationToken);

        if (communityEvent is null)
        {
            return Result.Failure<EventResponse>(CommunityLifeErrors.EventNotFound);
        }

        var caller = await _authorization.RequireEventWriteAsync(
            communityEvent, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<EventResponse>(caller.Error);
        }

        var revision = communityEvent.Revision;
        var applied = communityEvent.SetCapacity(
            command.Request.Capacity, command.Request.BaseRevision);

        if (applied.IsFailure)
        {
            return Result.Failure<EventResponse>(applied.Error);
        }

        communityEvent.MarkOwnChange(revision);
        _events.Update(communityEvent);
        await _waitlist.PromoteAsync(communityEvent, _clock.UtcNow, cancellationToken: cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(await _read.ToResponseAsync(communityEvent, cancellationToken));
    }
}
