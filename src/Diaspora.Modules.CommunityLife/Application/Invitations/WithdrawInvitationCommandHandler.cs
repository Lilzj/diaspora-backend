using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// Takes back an invitation that somebody has not answered yet.
/// <para>
/// <b>The other half of cancelling a link.</b> Whoever opens a link first can use it, so the wrong person may
/// have. Until 22 Dec 2026 only the person invited could end an invitation, and an administrator had to wait
/// for them to accept and then remove them, which is a harsher thing on their record than what happened.
/// </para>
/// <para>
/// They are not told, as they are not told of a removal, and they can ask to join like anybody else.
/// </para>
/// </summary>
public sealed class WithdrawInvitationCommandHandler
    : ICommandHandler<WithdrawInvitationCommand, MembershipResponse>
{
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public WithdrawInvitationCommandHandler(
        IOrganizationMembershipRepository memberships,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        IGuidGenerator guids,
        IClock clock)
    {
        _memberships = memberships;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _guids = guids;
        _clock = clock;
    }

    public async Task<Result<MembershipResponse>> Handle(
        WithdrawInvitationCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = await _authorization.RequireRoleAsync(
            OrganizationId.From(command.OrganizationId), MembershipRole.Administrator, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<MembershipResponse>(caller.Error);
        }

        var membership = await _memberships.GetAsync(
            OrganizationMembershipId.From(command.MembershipId), cancellationToken);

        if (membership is null || membership.OrganizationId.Value != command.OrganizationId)
        {
            return Result.Failure<MembershipResponse>(CommunityLifeErrors.MembershipNotFound);
        }

        // Not a request, which has its own answer, and which the person who made it is told about.
        if (membership.Status != MembershipStatus.Invited)
        {
            return Result.Failure<MembershipResponse>(CommunityLifeErrors.InvitationAnswered);
        }

        var withdrawn = membership.Reject(
            _guids.NewSequentialGuid(), _clock.UtcNow, caller.Value, reason: null);

        if (withdrawn.IsFailure)
        {
            return Result.Failure<MembershipResponse>(withdrawn.Error);
        }

        _memberships.Update(membership);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(OrganizationMapper.ToResponse(membership));
    }
}
