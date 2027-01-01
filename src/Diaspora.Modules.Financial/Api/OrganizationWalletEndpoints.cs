using Diaspora.Modules.Financial.Application.OrganizationWallets;
using Diaspora.Modules.Financial.Contracts.V1.Requests;
using Diaspora.Platform.Http;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Diaspora.Modules.Financial.Api;

/// <summary>What an organization was paid, and taking it out (1 Jan 2027).</summary>
internal static class OrganizationWalletEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/organizations/{organizationId:guid}/wallet", async (
                Guid organizationId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetOrganizationWalletQuery { OrganizationId = organizationId }, cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GetOrganizationWallet")
            .WithSummary("What an organization has, for the people who run it.");

        group.MapGet("/organizations/{organizationId:guid}/wallet/transactions", async (
                Guid organizationId,
                [FromQuery] DateTimeOffset? before,
                [FromQuery] Guid[]? excludeIds,
                [FromQuery] int? pageSize,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetOrganizationTransactionsQuery
                        {
                            OrganizationId = organizationId,
                            Before = before,
                            ExcludeIds = excludeIds ?? [],
                            PageSize = pageSize ?? Domain.Policies.FinancialLimits.DefaultLedgerPageSize
                        },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GetOrganizationWalletTransactions")
            .WithSummary("What changed an organization's wallet, newest first. Cursor-paged.");

        group.MapPost("/organizations/{organizationId:guid}/wallet/take-out", async (
                Guid organizationId,
                TakeOutOfOrganizationWalletRequest request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new TakeOutOfOrganizationWalletCommand
                        {
                            OrganizationId = organizationId,
                            Amount = request.Amount,
                            Currency = request.Currency,
                            IdempotencyKey = request.IdempotencyKey
                        },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("TakeOutOfOrganizationWallet")
            .WithSummary("Moves money from an organization's wallet into the caller's own. For its owners.");
    }
}
