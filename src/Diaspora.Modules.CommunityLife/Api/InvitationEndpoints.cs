using Diaspora.Modules.CommunityLife.Application.Invitations;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Platform.Http;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Diaspora.Modules.CommunityLife.Api;

/// <summary>
/// Private links that invite somebody into an organization, and taking an invitation back.
/// <para>
/// Three of the routes name the organization, as every membership route does. The one that opens a link
/// cannot: the person holding it has a code and has not been told whose it is.
/// </para>
/// </summary>
internal static class InvitationEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/organizations/{organizationId:guid}/invitation-links", async (
                Guid organizationId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new ListInvitationLinksQuery { OrganizationId = organizationId },
                        cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipManage)
            .WithName("ListOrganizationInvitationLinks")
            .WithSummary("The invitation links somebody could still open.");

        group.MapPost("/organizations/{organizationId:guid}/invitation-links", async (
                Guid organizationId,
                CreateInvitationLinkRequest? request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Created(
                    context,
                    await sender.Send(
                        new CreateInvitationLinkCommand
                        {
                            OrganizationId = organizationId,
                            Request = request ?? new CreateInvitationLinkRequest()
                        },
                        cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipManage)
            .WithName("CreateOrganizationInvitationLink")
            .WithSummary("Makes a private link that invites one person.");

        group.MapDelete("/organizations/{organizationId:guid}/invitation-links/{linkId:guid}", async (
                Guid organizationId,
                Guid linkId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new CancelInvitationLinkCommand
                        {
                            LinkId = linkId,
                            OrganizationId = organizationId
                        },
                        cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipManage)
            .WithName("CancelOrganizationInvitationLink")
            .WithSummary("Ends an invitation link before anybody opens it.");

        // The code travels in the body. An address is written down by every server it passes.
        group.MapPost("/invitation-links/open", async (
                OpenInvitationLinkRequest request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new OpenInvitationLinkCommand { Request = request },
                        cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipJoin)
            .WithName("OpenOrganizationInvitationLink")
            .WithSummary("Opens an invitation link, for the caller to accept or decline.");

        group.MapDelete(
                "/organizations/{organizationId:guid}/members/{membershipId:guid}/invitation",
                async (
                    Guid organizationId,
                    Guid membershipId,
                    ISender sender,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                    PlatformResults.Ok(
                        context,
                        await sender.Send(
                            new WithdrawInvitationCommand
                            {
                                MembershipId = membershipId,
                                OrganizationId = organizationId
                            },
                            cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipManage)
            .WithName("WithdrawOrganizationInvitation")
            .WithSummary("Takes back an invitation that has not been answered.");
    }
}
