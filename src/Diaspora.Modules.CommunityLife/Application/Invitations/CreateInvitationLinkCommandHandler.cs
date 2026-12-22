using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// Makes a private link that invites one person into an organization.
/// <para>
/// <b>An administrator, and not a moderator, who may invite by name.</b> A link lets in whoever opens it
/// first, so it is a decision about the organization and not about a person the moderator has in front of
/// them. The list of links says who they are for, and that is for administrators too, as the list of people
/// waiting is.
/// </para>
/// </summary>
public sealed class CreateInvitationLinkCommandHandler
    : ICommandHandler<CreateInvitationLinkCommand, InvitationLinkResponse>
{
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationInvitationLinkRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly OrganizationInvitationRules _rules;
    private readonly IOptions<CommunityLifeOptions> _options;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public CreateInvitationLinkCommandHandler(
        IOrganizationRepository organizations,
        IOrganizationInvitationLinkRepository links,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        OrganizationInvitationRules rules,
        IOptions<CommunityLifeOptions> options,
        IGuidGenerator guids,
        IClock clock)
    {
        _organizations = organizations;
        _links = links;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _rules = rules;
        _options = options;
        _guids = guids;
        _clock = clock;
    }

    public async Task<Result<InvitationLinkResponse>> Handle(
        CreateInvitationLinkCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var organizationId = OrganizationId.From(command.OrganizationId);

        var organization = await _organizations.GetAsync(organizationId, cancellationToken);

        if (organization is null)
        {
            return Result.Failure<InvitationLinkResponse>(CommunityLifeErrors.OrganizationNotFound);
        }

        var caller = await _authorization.RequireRoleAsync(
            organizationId, MembershipRole.Administrator, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<InvitationLinkResponse>(caller.Error);
        }

        var now = _clock.UtcNow;

        var allowed = await _rules.CheckAsync(organization, now, cancellationToken);

        if (allowed.IsFailure)
        {
            return Result.Failure<InvitationLinkResponse>(allowed.Error);
        }

        var code = InvitationCode.Generate();

        var link = OrganizationInvitationLink.Create(
            OrganizationInvitationLinkId.From(_guids.NewSequentialGuid()),
            organizationId,
            code,
            caller.Value,
            command.Request.Label,
            now,
            TimeSpan.FromDays(Math.Max(1, _options.Value.InvitationLinkLifetimeDays)));

        await _links.AddAsync(link, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(InvitationLinkMapper.ToResponse(link, code));
    }
}
