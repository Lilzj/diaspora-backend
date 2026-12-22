using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Memberships;

/// <summary>
/// Brings back somebody who was removed from an organization.
/// <para>
/// <b>Until 22 Dec 2026 a removal could not be undone by anybody.</b> The status machine allowed it
/// and no route did it. The person cannot rejoin, nobody can invite them, and there is no request to
/// approve, so one mistaken removal was final.
/// </para>
/// <para>
/// <b>An administrator decides, though a moderator may remove.</b> A moderator who could do both
/// would be able to overrule the administrator who removed somebody. Only administrators can read
/// who was removed, as well.
/// </para>
/// <para>
/// <b>There is no rank to compare.</b> An owner cannot be removed, so nobody who was removed holds a
/// role above an administrator's.
/// </para>
/// </summary>
public sealed class RestoreMemberCommandHandler
    : ICommandHandler<RestoreMemberCommand, MembershipResponse>
{
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public RestoreMemberCommandHandler(
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        IGuidGenerator guids,
        IClock clock)
    {
        _organizations = organizations;
        _memberships = memberships;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _guids = guids;
        _clock = clock;
    }

    public async Task<Result<MembershipResponse>> Handle(
        RestoreMemberCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var membership = await _memberships.GetAsync(
            OrganizationMembershipId.From(command.MembershipId), cancellationToken);

        if (membership is null
            || membership.OrganizationId.Value != command.OrganizationId)
        {
            return Result.Failure<MembershipResponse>(CommunityLifeErrors.MembershipNotFound);
        }

        var caller = await _authorization.RequireRoleAsync(
            membership.OrganizationId, MembershipRole.Administrator, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<MembershipResponse>(caller.Error);
        }

        // The renewal window starts again, as it does for anybody admitted today.
        var organization = await _organizations.GetAsync(
            membership.OrganizationId, cancellationToken);

        var restored = membership.Restore(
            _guids.NewSequentialGuid(),
            _clock.UtcNow,
            caller.Value,
            organization?.MembershipPolicy.RenewalMonths);

        if (restored.IsFailure)
        {
            return Result.Failure<MembershipResponse>(restored.Error);
        }

        _memberships.Update(membership);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(OrganizationMapper.ToResponse(membership));
    }
}
