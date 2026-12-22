using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>
/// Makes the member who was asked the owner, and whoever asked them an administrator.
/// <para>
/// <b>In one save</b>, so the organization always has an owner. Another owner it may have keeps their
/// place: only the one who asked gives theirs up.
/// </para>
/// </summary>
public sealed class AcceptOwnershipCommandHandler : ICommandHandler<AcceptOwnershipCommand>
{
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly OwnershipOfferReadContext _read;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public AcceptOwnershipCommandHandler(
        IOrganizationMembershipRepository memberships,
        OwnershipOfferReadContext read,
        CommunityLifeAuthorizationService authorization,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _memberships = memberships;
        _read = read;
        _authorization = authorization;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<Result> Handle(
        AcceptOwnershipCommand command, CancellationToken cancellationToken)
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

        // The tracked read for both, because both change.
        var owner = await _memberships.FindAsync(
            offer.OrganizationId, offer.OfferedBy, cancellationToken);
        var member = await _memberships.FindAsync(
            offer.OrganizationId, offer.OfferedTo, cancellationToken);

        if (owner is null || member is null)
        {
            return Result.Failure(CommunityLifeErrors.OwnershipOfferNotOpen);
        }

        var now = _clock.UtcNow;

        // The member as the one who changed both. Nothing moved until they said yes.
        Result[] steps =
        [
            offer.Accept(now),
            owner.ChangeRole(MembershipRole.Administrator, now, caller.Value),
            member.ChangeRole(MembershipRole.Owner, now, caller.Value)
        ];

        if (Array.Find(steps, step => step.IsFailure) is { } failure)
        {
            return failure;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
