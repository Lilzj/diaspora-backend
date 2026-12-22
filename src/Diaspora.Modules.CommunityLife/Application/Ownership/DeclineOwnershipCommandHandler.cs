using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>The member who was asked says no. Nothing changes but the offer.</summary>
public sealed class DeclineOwnershipCommandHandler : ICommandHandler<DeclineOwnershipCommand>
{
    private readonly OwnershipOfferReadContext _read;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public DeclineOwnershipCommandHandler(
        OwnershipOfferReadContext read,
        CommunityLifeAuthorizationService authorization,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _read = read;
        _authorization = authorization;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result> Handle(
        DeclineOwnershipCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure(caller.Error);
        }

        var offer = await _read.FindToAnswerAsync(
            command.OrganizationId, command.OfferId, caller.Value, cancellationToken);

        if (offer is null)
        {
            return Result.Failure(CommunityLifeErrors.OwnershipOfferNotOpen);
        }

        var declined = offer.Decline(_clock.UtcNow, command.Request.Reason);

        if (declined.IsFailure)
        {
            return declined;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
