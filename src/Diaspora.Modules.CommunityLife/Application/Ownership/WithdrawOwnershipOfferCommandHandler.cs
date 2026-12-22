using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>Takes back an offer nobody has answered. Any owner may, not only the one who made it.</summary>
public sealed class WithdrawOwnershipOfferCommandHandler
    : ICommandHandler<WithdrawOwnershipOfferCommand>
{
    private readonly IOrganizationOwnershipOfferRepository _offers;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public WithdrawOwnershipOfferCommandHandler(
        IOrganizationOwnershipOfferRepository offers,
        CommunityLifeAuthorizationService authorization,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _offers = offers;
        _authorization = authorization;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result> Handle(
        WithdrawOwnershipOfferCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var organizationId = OrganizationId.From(command.OrganizationId);

        var caller = await _authorization.RequireRoleAsync(
            organizationId, MembershipRole.Owner, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure(caller.Error);
        }

        var offer = await _offers.FindLatestAsync(organizationId, cancellationToken);

        if (offer is null || offer.Id.Value != command.OfferId)
        {
            return Result.Failure(CommunityLifeErrors.OwnershipOfferNotOpen);
        }

        var closed = offer.Close(_clock.UtcNow);

        if (closed.IsFailure)
        {
            return closed;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
