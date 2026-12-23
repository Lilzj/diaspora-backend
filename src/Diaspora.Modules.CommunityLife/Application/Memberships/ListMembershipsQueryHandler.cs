using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Application.Services;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Application.Memberships;

/// <summary>
/// An organization's members.
/// <para>
/// <b>Who may read the list is the body's decision, and the default is closed.</b> Who belongs to a
/// support group, a political association or a congregation is among the most consequential facts this
/// module holds about a person. A body that opens its list shows it to its own members; whoever runs
/// it sees it either way.
/// </para>
/// <para>
/// <b>Another member reads who belongs, as what and since when, and nothing more.</b> A body anybody
/// may join admits a stranger at once. The rest, names included, is for whoever runs it.
/// </para>
/// <para>
/// <b>Pending rows are for administrators only</b>, whatever the body's list policy. Somebody's
/// application is not yet a membership, and showing it to the room would tell everybody who asked
/// and was not answered.
/// </para>
/// </summary>
public sealed class ListMembershipsQueryHandler
    : IQueryHandler<ListMembershipsQuery, MembershipPageResponse>
{
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IMemberProfileService _members;
    private readonly ILeavingMembers _leaving;

    public ListMembershipsQueryHandler(
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        CommunityLifeAuthorizationService authorization,
        IMemberProfileService members,
        ILeavingMembers leaving)
    {
        _organizations = organizations;
        _memberships = memberships;
        _authorization = authorization;
        _members = members;
        _leaving = leaving;
    }

    public async Task<Result<MembershipPageResponse>> Handle(
        ListMembershipsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var organizationId = OrganizationId.From(query.OrganizationId);

        var organization = await _organizations.GetAsync(organizationId, cancellationToken);

        if (organization is null)
        {
            return Result.Failure<MembershipPageResponse>(
                CommunityLifeErrors.OrganizationNotFound);
        }

        var viewer = await _authorization.FindMembershipAsync(organizationId, cancellationToken);

        // Staff read the list as its administrators do, so a moderator can review a body they were
        // asked about. A read only: every change to a membership goes through the role checks,
        // which staff never pass.
        var isAdministrator = _authorization.IsStaff
            || await _authorization.AdministersAsync(organization, viewer, cancellationToken);

        if (!isAdministrator
            && !(organization.MembershipPolicy.IsMembershipPublic && viewer?.IsCurrent == true))
        {
            return Result.Failure<MembershipPageResponse>(viewer?.IsCurrent == true
                ? CommunityLifeErrors.MemberListPrivate
                : CommunityLifeErrors.NotOrganizationMember);
        }

        var statuses = ResolveStatuses(query, isAdministrator);

        var page = await _memberships.SearchAsync(
            new MembershipQueryFilter
            {
                OrganizationId = organizationId,
                Statuses = statuses,
                MinimumRole = CommunityLifeSharedMapper.ParseEnum<MembershipRole>(
                    query.MinimumRole),
                SearchTerm = query.SearchTerm,

                // Whoever runs the organization still sees somebody who may be back tomorrow.
                Without = isAdministrator ? [] : await _leaving.ListAsync(cancellationToken),
                Cursor = query.Cursor,
                Limit = Math.Clamp(query.Limit ?? 20, 1, CommunityLifeLimits.MaxPageSize)
            },
            cancellationToken);

        return Result.Success(new MembershipPageResponse
        {
            Items = isAdministrator
                ? await ToNamedAsync(page.Items, cancellationToken)
                : [.. page.Items.Select(OrganizationMapper.ToFellowMember)],
            NextCursor = page.NextCursor,
            HasMore = page.HasMore
        });
    }

    /// <summary>Everything about each of them, with their name. One call for the page.</summary>
    private async Task<IReadOnlyList<MembershipResponse>> ToNamedAsync(
        IReadOnlyList<OrganizationMembership> memberships, CancellationToken cancellationToken)
    {
        var profiles = await _members.ResolveAsync(
            [.. memberships.Select(membership => membership.MemberUserId)], cancellationToken);

        return
        [
            .. memberships.Select(membership => OrganizationMapper.ToResponse(membership) with
            {
                DisplayName = profiles.GetValueOrDefault(membership.MemberUserId.Value)?.DisplayName
            })
        ];
    }

    /// <summary>
    /// The statuses this caller is allowed to ask for, whatever they asked for.
    /// <para>
    /// A non-administrator's request is narrowed to active rather than refused, so a client that
    /// sends the administrator's filter gets the member's answer instead of an error it cannot act
    /// on.
    /// </para>
    /// </summary>
    private static List<MembershipStatus> ResolveStatuses(
        ListMembershipsQuery query, bool isAdministrator)
    {
        if (!isAdministrator || query.Statuses is not { Count: > 0 })
        {
            return [MembershipStatus.Active];
        }

        var parsed = query.Statuses
            .Select(CommunityLifeSharedMapper.ParseEnum<MembershipStatus>)
            .OfType<MembershipStatus>()
            .Distinct()
            .ToList();

        return parsed.Count == 0 ? [MembershipStatus.Active] : parsed;
    }
}
