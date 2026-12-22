using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Rsvps;
using Diaspora.Modules.CommunityLife.Observability;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Rsvps;

/// <summary>
/// Withdraws the caller from an event.
/// <para>
/// <b>The waiting list is promoted in the same transaction that freed the place.</b> That is the
/// whole reason this is not two commands. Who is promoted, and in what order, is
/// <see cref="RsvpWithdrawalService"/>'s: an erased member's place goes to the next in line by the
/// same rule.
/// </para>
/// </summary>
public sealed class WithdrawRsvpCommandHandler
    : ICommandHandler<WithdrawRsvpCommand, RsvpResponse>
{
    private readonly IEventRsvpRepository _rsvps;
    private readonly RsvpWithdrawalService _withdrawals;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IClock _clock;

    public WithdrawRsvpCommandHandler(
        IEventRsvpRepository rsvps,
        RsvpWithdrawalService withdrawals,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        IClock clock)
    {
        _rsvps = rsvps;
        _withdrawals = withdrawals;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _clock = clock;
    }

    public async Task<Result<RsvpResponse>> Handle(
        WithdrawRsvpCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure<RsvpResponse>(caller.Error);
        }

        var eventId = CommunityEventId.From(command.EventId);

        var rsvp = await _rsvps.FindAsync(eventId, caller.Value, cancellationToken);

        if (rsvp is null)
        {
            return Result.Failure<RsvpResponse>(CommunityLifeErrors.RsvpNotFound);
        }

        var withdrawn = await _withdrawals.WithdrawAsync(
            rsvp, command.Request.Reason, _clock.UtcNow, cancellationToken);

        if (withdrawn.IsFailure)
        {
            return Result.Failure<RsvpResponse>(withdrawn.Error);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        CommunityLifeTelemetry.RsvpsWithdrawn.Add(1);

        return Result.Success(CommunityEventMapper.ToResponse(rsvp));
    }
}
