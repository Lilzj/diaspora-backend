using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Invitations;

/// <summary>
/// Opens an invitation link, which gives whoever opened it an invitation of their own to answer.
/// <para>
/// <b>Opening is not joining.</b> What it leaves is the same pending invitation an administrator makes by
/// name, and the person accepts or declines it on the organization's page. Until they do, nothing says that
/// they belong.
/// </para>
/// <para>
/// <b>It is spent on somebody it can do something for, and on nobody else.</b> A member, or somebody who has
/// an invitation waiting, is shown what they have and the link stays open. So an administrator can try the
/// link they are about to send, and one person opening it twice arrives at the same place both times.
/// </para>
/// <para>
/// <b>A link is worth what whoever made it may do now.</b> Once they stop running the organization, their
/// links open nothing. An administrator who was removed would otherwise go on letting people in for a week.
/// The same while the organization is closing with the account of the last person in it.
/// </para>
/// </summary>
public sealed class OpenInvitationLinkCommandHandler
    : ICommandHandler<OpenInvitationLinkCommand, MembershipResponse>
{
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IOrganizationInvitationLinkRepository _links;
    private readonly IUnitOfWork _unitOfWork;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public OpenInvitationLinkCommandHandler(
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        IOrganizationInvitationLinkRepository links,
        IUnitOfWork unitOfWork,
        CommunityLifeAuthorizationService authorization,
        IGuidGenerator guids,
        IClock clock)
    {
        _organizations = organizations;
        _memberships = memberships;
        _links = links;
        _unitOfWork = unitOfWork;
        _authorization = authorization;
        _guids = guids;
        _clock = clock;
    }

    public async Task<Result<MembershipResponse>> Handle(
        OpenInvitationLinkCommand command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var caller = _authorization.RequireCaller();

        if (caller.IsFailure)
        {
            return Result.Failure<MembershipResponse>(caller.Error);
        }

        var link = InvitationCode.TryParse(command.Request.Code) is { } code
            ? await _links.FindByCodeAsync(code, cancellationToken)
            : null;

        if (link is null)
        {
            return Result.Failure<MembershipResponse>(CommunityLifeErrors.InvitationNotFound);
        }

        var existing = await _memberships.FindAsync(
            link.OrganizationId, caller.Value, cancellationToken);

        if (existing is { Status: MembershipStatus.Active or MembershipStatus.Invited })
        {
            return Result.Success(OrganizationMapper.ToResponse(existing));
        }

        var now = _clock.UtcNow;

        var organization = await StillInvitingAsync(link, now, cancellationToken);

        if (organization.IsFailure)
        {
            return Result.Failure<MembershipResponse>(organization.Error);
        }

        // The organization's decision about this person, and a link was never made with them in mind.
        if (existing?.Status == MembershipStatus.Removed)
        {
            return Result.Failure<MembershipResponse>(CommunityLifeErrors.MembershipRemoved);
        }

        var renewalMonths = organization.Value.MembershipPolicy.RenewalMonths;

        var membership = existing is null
            ? OrganizationMembership.Open(
                OrganizationMembershipId.From(_guids.NewSequentialGuid()),
                link.OrganizationId,
                caller.Value,
                MembershipStatus.Invited,
                MembershipRole.Member,
                _guids.NewSequentialGuid(),
                now,
                invitedBy: link.CreatedByUserId,
                renewalMonths: renewalMonths)
            : Reopen(existing, link, renewalMonths, now);

        if (membership.IsFailure)
        {
            return Result.Failure<MembershipResponse>(membership.Error);
        }

        var used = link.Use(caller.Value, now);

        if (used.IsFailure)
        {
            return Result.Failure<MembershipResponse>(used.Error);
        }

        if (existing is null)
        {
            await _memberships.AddAsync(membership.Value, cancellationToken);
        }
        else
        {
            _memberships.Update(membership.Value);
        }

        _links.Update(link);

        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception)
            when (exception is ConcurrencyConflictException or DuplicateRecordException)
        {
            if (await AfterLosingARaceAsync(link, caller.Value, cancellationToken) is { } answer)
            {
                return answer;
            }

            throw;
        }

        return Result.Success(OrganizationMapper.ToResponse(membership.Value));
    }

    /// <summary>
    /// The organization a link lets somebody into, or why it does not any more. The link first, because
    /// that is what the person holding it can do something about.
    /// </summary>
    private async Task<Result<Organization>> StillInvitingAsync(
        OrganizationInvitationLink link, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var open = link.CanBeOpened(now);

        if (open.IsFailure)
        {
            return Result.Failure<Organization>(open.Error);
        }

        var organization = await _organizations.GetAsync(link.OrganizationId, cancellationToken);

        var maker = await _memberships.FindCurrentAsync(
            link.OrganizationId, link.CreatedByUserId, cancellationToken);

        if (organization is null
            || maker?.CanAdminister != true
            || await _authorization.IsHiddenByLeavingAsync(organization, cancellationToken))
        {
            return Result.Failure<Organization>(CommunityLifeErrors.InvitationCancelled);
        }

        return organization.AcceptsMembership
            ? Result.Success(organization)
            : Result.Failure<Organization>(CommunityLifeErrors.MembershipClosed);
    }

    /// <summary>
    /// What a link does for somebody the organization already has a record of.
    /// <para>
    /// <b>Two of them are let in at once.</b> Somebody who asked to join has said yes already, and now so has
    /// an administrator. Somebody whose membership ran out never gave it up, and has no other way back into
    /// an organization that decides who may join: a lapse leads to active and to nowhere they could ask from.
    /// </para>
    /// <para>
    /// Somebody who left, or was declined, is asked again.
    /// </para>
    /// </summary>
    private Result<OrganizationMembership> Reopen(
        OrganizationMembership existing,
        OrganizationInvitationLink link,
        int? renewalMonths,
        DateTimeOffset now)
    {
        var moved = existing.Status is MembershipStatus.Requested or MembershipStatus.Lapsed
            ? existing.MoveTo(
                MembershipStatus.Active,
                _guids.NewSequentialGuid(),
                now,
                link.CreatedByUserId,
                renewalMonths: renewalMonths)
            : existing.InviteAgain(
                MembershipRole.Member, _guids.NewSequentialGuid(), now, link.CreatedByUserId);

        return moved.IsFailure
            ? Result.Failure<OrganizationMembership>(moved.Error)
            : Result.Success(existing);
    }

    /// <summary>
    /// Two people opened the link at the same moment, or one person did twice, and this is the one whose
    /// save was refused. Null when nobody used it, and something else changed: an administrator cancelled it
    /// just then, for example.
    /// </summary>
    private async Task<Result<MembershipResponse>?> AfterLosingARaceAsync(
        OrganizationInvitationLink link, UserId caller, CancellationToken cancellationToken)
    {
        var first = await _links.FindWhoWasFirstAsync(link.Id, cancellationToken);

        if (first is null)
        {
            return null;
        }

        var theirs = first == caller
            ? await _memberships.FindAsync(link.OrganizationId, caller, cancellationToken)
            : null;

        return theirs is null
            ? Result.Failure<MembershipResponse>(CommunityLifeErrors.InvitationUsed)
            : Result.Success(OrganizationMapper.ToResponse(theirs));
    }
}
