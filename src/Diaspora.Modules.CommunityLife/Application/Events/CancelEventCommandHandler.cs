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
/// Calls an event off and releases every place.
/// <para>
/// <b>How each response is released is <see cref="EventCancellationService"/>'s</b>, shared with the
/// erasure of an organiser's account, which calls off what they were still running.
/// </para>
/// <para>
/// <b>Released in batches inside one transaction.</b> A festival with two thousand responses is
/// released in pages rather than loaded whole, and the whole release commits with the cancellation —
/// an event marked cancelled while half its guest list still held places would tell those people
/// they were expected somewhere that is not happening.
/// </para>
/// </summary>
public sealed class CancelEventCommandHandler
    : ICommandHandler<CancelEventCommand, EventResponse>
{
    private readonly ICommunityEventRepository _events;
    private readonly EventCancellationService _cancellations;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly CommunityEventReadContext _read;
    private readonly IClock _clock;

    public CancelEventCommandHandler(
        ICommunityEventRepository events,
        EventCancellationService cancellations,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        CommunityEventReadContext read,
        IClock clock)
    {
        _events = events;
        _cancellations = cancellations;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _read = read;
        _clock = clock;
    }

    public async Task<Result<EventResponse>> Handle(
        CancelEventCommand command, CancellationToken cancellationToken)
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

        var now = _clock.UtcNow;

        // Cancelled first, so the domain event carries the number of people it affected rather
        // than a count the release has already driven to zero.
        var cancelled = _cancellations.Cancel(
            communityEvent, caller.Value, command.Request.Reason, now);

        if (cancelled.IsFailure)
        {
            return Result.Failure<EventResponse>(cancelled.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        await ReleaseResponsesAsync(communityEvent.Id, now, cancellationToken);

        return Result.Success(await _read.ToResponseAsync(communityEvent, cancellationToken));
    }

    /// <summary>Releases every response, a page at a time, each saved before the next is read.</summary>
    private async Task ReleaseResponsesAsync(
        CommunityEventId eventId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        while (await _cancellations.ReleaseNextAsync(eventId, now, cancellationToken) > 0)
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
    }
}
