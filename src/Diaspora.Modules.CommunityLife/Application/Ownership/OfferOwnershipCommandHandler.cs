using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>
/// Asks a member to take an organization over.
/// <para>
/// Any member may be asked, whatever their role, as any member could be made the owner before. One at a
/// time: whoever was asked is told that the organization is theirs if they want it.
/// </para>
/// </summary>
public sealed class OfferOwnershipCommandHandler
    : ICommandHandler<OfferOwnershipCommand, OwnershipOfferResponse>
{
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IOrganizationOwnershipOfferRepository _offers;
    private readonly OwnershipOfferReadContext _read;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;
    private readonly IOptions<CommunityLifeOptions> _options;

    public OfferOwnershipCommandHandler(
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        IOrganizationOwnershipOfferRepository offers,
        OwnershipOfferReadContext read,
        CommunityLifeAuthorizationService authorization,
        IUnitOfWork unitOfWork,
        IGuidGenerator guids,
        IClock clock,
        IOptions<CommunityLifeOptions> options)
    {
        _organizations = organizations;
        _memberships = memberships;
        _offers = offers;
        _read = read;
        _authorization = authorization;
        _unitOfWork = unitOfWork;
        _guids = guids;
        _clock = clock;
        _options = options;
    }

    public async Task<Result<OwnershipOfferResponse>> Handle(
        OfferOwnershipCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var organizationId = OrganizationId.From(command.OrganizationId);
        var organization = await _organizations.GetAsync(organizationId, cancellationToken);

        if (organization is null)
        {
            return Result.Failure<OwnershipOfferResponse>(CommunityLifeErrors.OrganizationNotFound);
        }

        var caller = await _authorization.RequireRoleAsync(
            organizationId, MembershipRole.Owner, cancellationToken);

        if (caller.IsFailure)
        {
            return Result.Failure<OwnershipOfferResponse>(caller.Error);
        }

        if (organization.Status == OrganizationStatus.Archived)
        {
            return Result.Failure<OwnershipOfferResponse>(
                CommunityLifeErrors.OrganizationArchivedImmutable);
        }

        var member = await _memberships.GetAsync(
            OrganizationMembershipId.From(command.Request.MembershipId), cancellationToken);

        if (member is not { IsCurrent: true }
            || member.OrganizationId != organizationId
            || member.Role == MembershipRole.Owner)
        {
            return Result.Failure<OwnershipOfferResponse>(
                CommunityLifeErrors.OwnershipOfferRecipientInvalid);
        }

        var now = _clock.UtcNow;
        var last = await _offers.FindLatestAsync(organizationId, cancellationToken);

        if (last is { Status: OwnershipOfferStatus.Offered })
        {
            if (await _read.IsOpenAsync(last, cancellationToken))
            {
                return Result.Failure<OwnershipOfferResponse>(
                    CommunityLifeErrors.OwnershipOfferAlreadyOpen);
            }

            // It ran out, or one of the two has moved on. In a save of its own: the database takes one
            // open offer for each organization, and could meet the new one first.
            last.Close(now);
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }

        var offer = OrganizationOwnershipOffer.Make(
            OrganizationOwnershipOfferId.From(_guids.NewSequentialGuid()),
            organizationId,
            caller.Value,
            member.MemberUserId,
            command.Request.Message,
            now,
            now.AddDays(_options.Value.OwnershipOfferDays));

        await _offers.AddAsync(offer, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Success(await _read.ToResponseAsync(offer, caller.Value, cancellationToken));
    }
}
