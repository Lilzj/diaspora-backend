using Diaspora.Modules.CommunityLife.Application.Ownership;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;
using Diaspora.Platform.Http;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Diaspora.Modules.CommunityLife.Api;

/// <summary>
/// Handing an organization over: an owner asks, and the member accepts or declines.
/// <para>
/// Two routes for the answer rather than one that takes a yes or a no, because they do not ask the same
/// of the caller. Anybody may decline. Accepting takes what running an organization takes.
/// </para>
/// </summary>
internal static class OwnershipEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/organizations/{organizationId:guid}/ownership-offers/latest", async (
                Guid organizationId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetOwnershipOfferQuery { OrganizationId = organizationId },
                        cancellationToken)))
            .RequireAuthorization()
            .WithName("GetLatestOwnershipOffer")
            .WithSummary("The last offer to hand an organization over, for its owners and the member asked.");

        group.MapPost("/organizations/{organizationId:guid}/ownership-offers", async (
                Guid organizationId,
                OfferOwnershipRequest request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Created(
                    context,
                    await sender.Send(
                        new OfferOwnershipCommand
                        {
                            OrganizationId = organizationId,
                            Request = request
                        },
                        cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.MembershipManage)
            .WithName("OfferOrganizationOwnership")
            .WithSummary("Asks a member to take an organization over.");

        group.MapDelete(
                "/organizations/{organizationId:guid}/ownership-offers/{offerId:guid}",
                async (
                    Guid organizationId,
                    Guid offerId,
                    ISender sender,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                    PlatformResults.Ok(
                        context,
                        await sender.Send(
                            new WithdrawOwnershipOfferCommand
                            {
                                OrganizationId = organizationId,
                                OfferId = offerId
                            },
                            cancellationToken)))
            .RequireAuthorization()
            .WithName("WithdrawOwnershipOffer")
            .WithSummary("Takes back an offer nobody has answered.");

        group.MapPost(
                "/organizations/{organizationId:guid}/ownership-offers/{offerId:guid}/accept",
                async (
                    Guid organizationId,
                    Guid offerId,
                    ISender sender,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                    PlatformResults.Ok(
                        context,
                        await sender.Send(
                            new AcceptOwnershipCommand
                            {
                                OrganizationId = organizationId,
                                OfferId = offerId
                            },
                            cancellationToken)))
            .RequireAuthorization(CommunityLifePolicies.OrganizationCreate)
            .WithName("AcceptOwnershipOffer")
            .WithSummary("The member who was asked takes the organization over.");

        group.MapPost(
                "/organizations/{organizationId:guid}/ownership-offers/{offerId:guid}/decline",
                async (
                    Guid organizationId,
                    Guid offerId,
                    DeclineOwnershipRequest? request,
                    ISender sender,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                    PlatformResults.Ok(
                        context,
                        await sender.Send(
                            new DeclineOwnershipCommand
                            {
                                OrganizationId = organizationId,
                                OfferId = offerId,
                                Request = request ?? new DeclineOwnershipRequest()
                            },
                            cancellationToken)))
            .RequireAuthorization()
            .WithName("DeclineOwnershipOffer")
            .WithSummary("The member who was asked says no.");
    }
}
