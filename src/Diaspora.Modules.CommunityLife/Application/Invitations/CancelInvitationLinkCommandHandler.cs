using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// Ends an invitation link before anybody opens it. Any administrator may, whoever made it.
/// <para>
/// Once it is opened there is an invitation in somebody's name, and that is taken back with
/// <see cref="WithdrawInvitationCommandHandler"/>.
/// </para>
/// </summary>
public sealed class CancelInvitationLinkCommandHandler
    : ICommandHandler<CancelInvitationLinkCommand, InvitationLinkResponse>
{
    private readonly IOrganizationInvitationLinkRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IClock _clock;

    public CancelInvitationLinkCommandHandler(
        IOrganizationInvitationLinkRepository links,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        IClock clock)
    {
        _links = links;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _clock = clock;
    }

    public async Task<Result<InvitationLinkResponse>> Handle(
        CancelInvitationLinkCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        // Before the link is looked for, so the answer never says whether there is one.
        var caller = await _authorization.RequireRoleAsync(
            OrganizationId.From(command.OrganizationId), MembershipRole.Administrator, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<InvitationLinkResponse>(caller.Error);
        }

        var link = await _links.GetAsync(
            OrganizationInvitationLinkId.From(command.LinkId), cancellationToken);

        if (link is null || link.OrganizationId.Value != command.OrganizationId)
        {
            return Result.Failure<InvitationLinkResponse>(CommunityLifeErrors.InvitationLinkNotFound);
        }

        var cancelled = link.Cancel(_clock.UtcNow);

        if (cancelled.IsFailure)
        {
            return Result.Failure<InvitationLinkResponse>(cancelled.Error);
        }

        _links.Update(link);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(InvitationLinkMapper.ToResponse(link));
    }
}
