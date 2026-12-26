using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Memberships;

/// <summary>
/// The caller takes back a request to join that has not been answered yet.
/// <para>
/// Nobody is told. The request is gone from the administrators' list, and so is what the caller wrote with it.
/// </para>
/// <para>
/// <b>An answer that came first stands.</b> The aggregate refuses a request that is no longer waiting, and the
/// revision refuses whichever of two saves at the same moment comes second.
/// </para>
/// </summary>
public sealed class WithdrawMembershipRequestCommandHandler
    : ICommandHandler<WithdrawMembershipRequestCommand>
{
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public WithdrawMembershipRequestCommandHandler(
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

    public async Task<Result> Handle(
        WithdrawMembershipRequestCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure(caller.Error);
        }

        // The organization is not looked up. Somebody can take back what they asked of one that has closed or
        // gone private since, and that they can no longer open.
        var membership = await _memberships.FindAsync(
            OrganizationId.From(command.OrganizationId), caller.Value, cancellationToken);

        if (membership is null)
        {
            return Result.Failure(CommunityLifeErrors.MembershipNotFound);
        }

        var withdrawn = membership.WithdrawRequest(_guids.NewSequentialGuid(), _clock.UtcNow);

        if (withdrawn.IsFailure)
        {
            return withdrawn;
        }

        _memberships.Update(membership);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}
