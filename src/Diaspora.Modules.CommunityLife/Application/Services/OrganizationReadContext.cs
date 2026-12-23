using Diaspora.Modules.CommunityLife.Application.Mapping;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Assembles everything an organization response needs, once, for whichever handler asked.
/// <para>
/// <b>Rendering one body means answering three questions that live in three places:</b> what its
/// type is called, whether the caller is a member of it, and whether they may administer it. Every
/// handler that returns an organization needs all three, and written out at each call site the
/// administrator check is the one that would eventually be written wrong — the consequence being an
/// edit button offered to somebody the write path will refuse.
/// </para>
/// <para>
/// <b>There is deliberately no card equivalent here.</b> An organization summary is a pure
/// projection of the aggregate — it names no type and shows no viewer state — so a directory maps
/// straight through <c>OrganizationMapper.ToSummary</c> and issues no queries at all. Routing it
/// through a service that took a cancellation token would invite somebody to add a per-row lookup
/// to it later, which is how a twenty-row page becomes twenty-one round trips.
/// </para>
/// </summary>
public sealed class OrganizationReadContext
{
    private readonly CommunityLifeCatalogResolver _catalog;
    private readonly CommunityLifeAuthorizationService _authorization;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly ILeavingMembers _leaving;

    public OrganizationReadContext(
        CommunityLifeCatalogResolver catalog,
        CommunityLifeAuthorizationService authorization,
        IOrganizationMembershipRepository memberships,
        ILeavingMembers leaving)
    {
        _catalog = catalog;
        _authorization = authorization;
        _memberships = memberships;
        _leaving = leaving;
    }

    /// <summary>The full detail response for one organization.</summary>
    public async Task<OrganizationResponse> ToResponseAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        var type = await _catalog.RequireTypeAsync(
            organization.OrganizationTypeKey, allowRetired: true, cancellationToken);

        var membership = await _authorization.FindMembershipAsync(
            organization.Id, cancellationToken);

        var isAdministrator = await _authorization.AdministersAsync(
            organization, membership, cancellationToken);

        // The administrators' figures (the pending-request count) are also shown to staff reviewing
        // the body. A read detail only: it tells nobody they may administer the page, and staff
        // may not.
        var seesAdministratorFigures = isAdministrator || _authorization.IsStaff;

        // **Who a message to this organization reaches.**
        //
        // An organization is not a user, so it cannot be the other party in a conversation. The
        // client had nothing to address but the organization's own identifier and sent that —
        // and `POST /conversations` took it, storing a conversation whose counterparty was not a
        // person. Nothing could deliver to it and it rendered as "Unknown".
        //
        // The owner rather than `CreatedByUserId`: ownership can be handed on, and the person who
        // answers is whoever holds it now.
        var owner = await _memberships.FindOwnerAsync(organization.Id, cancellationToken);

        var response = OrganizationMapper.ToResponse(
            organization,
            type.IsSuccess ? type.Value : null,
            membership,
            seesAdministratorFigures,
            owner?.MemberUserId.Value);

        // Whoever runs the page saves its leaders as a whole, so they still read all of them.
        return seesAdministratorFigures
            ? response
            : OrganizationMapper.WithoutLeaving(response, await _leaving.ListAsync(cancellationToken));
    }
}
