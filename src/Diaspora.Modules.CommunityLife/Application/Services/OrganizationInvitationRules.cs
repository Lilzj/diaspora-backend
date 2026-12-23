using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Invitations;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Options;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Whether an organization may invite somebody now, by link or by name.
/// <para>
/// <b>The owner's two rules, 22 Dec 2026: only once it is published, and only so many people in a day.</b>
/// Before them a draft nobody had looked at could write its name into the inbox of anybody whose identifier
/// it held, as often as it liked. Both ways of inviting ask here, because a limit on one of them would only
/// say which one to use.
/// </para>
/// <para>
/// Two administrators inviting at the same moment can pass the limit by one. That is not worth a lock: the
/// number is there to stop hundreds.
/// </para>
/// </summary>
public sealed class OrganizationInvitationRules
{
    private readonly IOrganizationInvitationLinkRepository _links;
    private readonly IOptions<CommunityLifeOptions> _options;

    public OrganizationInvitationRules(
        IOrganizationInvitationLinkRepository links, IOptions<CommunityLifeOptions> options)
    {
        _links = links;
        _options = options;
    }

    public async Task<Result> CheckAsync(
        Organization organization, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        if (organization.Status is OrganizationStatus.Draft or OrganizationStatus.Submitted)
        {
            return Result.Failure(CommunityLifeErrors.InvitationNeedsPublishing);
        }

        if (organization.MembershipPolicy.Kind == MembershipPolicyKind.Closed)
        {
            return Result.Failure(CommunityLifeErrors.InvitationsClosed);
        }

        // Archived, or held by the safety team.
        if (!organization.AcceptsMembership)
        {
            return Result.Failure(CommunityLifeErrors.MembershipClosed);
        }

        var inADay = _options.Value.MaxInvitationsPerOrganizationPerDay;

        var invited = await _links.CountInvitedSinceAsync(
            organization.Id, now.AddDays(-1), cancellationToken);

        return invited < inADay
            ? Result.Success()
            : Result.Failure(CommunityLifeErrors.TooManyInvitations(inADay));
    }
}
