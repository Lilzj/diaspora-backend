using Diaspora.Modules.Financial.Application.DirectPayments;
using Diaspora.Modules.Financial.Contracts.V1.Requests;
using Diaspora.Platform.Http;
using MediatR;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Diaspora.Modules.Financial.Api;

/// <summary>
/// One member paying another from their wallet, and giving it back (1 Jan 2027).
/// <para>
/// A route of its own beside <c>/payment-intents</c>, because nothing here waits for a provider: the payment is made, or
/// it is not.
/// </para>
/// </summary>
internal static class DirectPaymentEndpoints
{
    public static void Map(RouteGroupBuilder group)
    {
        ArgumentNullException.ThrowIfNull(group);

        group.MapGet("/direct-payments/quote", async (
                [FromQuery] string subjectType,
                [FromQuery] Guid subjectId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetDirectPaymentQuoteQuery { SubjectType = subjectType, SubjectId = subjectId },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GetDirectPaymentQuote")
            .WithSummary("What something costs, and whether the caller can pay for it from their wallet.");

        group.MapPost("/direct-payments", async (
                PayDirectlyRequest request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new PayDirectlyCommand
                        {
                            SubjectType = request.SubjectType,
                            SubjectId = request.SubjectId,
                            Amount = request.Amount,
                            Currency = request.Currency,
                            IdempotencyKey = request.IdempotencyKey
                        },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("PayDirectly")
            .WithSummary("Pays another member for something, from the caller's wallet into theirs.");

        group.MapGet("/direct-payments/received", async (
                [FromQuery] DateTimeOffset? before,
                [FromQuery] Guid[]? excludeIds,
                [FromQuery] int? take,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetReceivedPaymentsQuery
                        {
                            Before = before,
                            ExcludeIds = excludeIds ?? [],
                            Take = take ?? Domain.Policies.FinancialLimits.DefaultLedgerPageSize
                        },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GetReceivedPayments")
            .WithSummary("What other members paid the caller. Cursor-paged.");

        group.MapGet("/direct-payments/{paymentIntentId:guid}", async (
                Guid paymentIntentId,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GetDirectPaymentQuery { PaymentIntentId = paymentIntentId },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GetDirectPayment")
            .WithSummary("One payment between two members, for either of them.");

        group.MapPost("/direct-payments/{paymentIntentId:guid}/give-back", async (
                Guid paymentIntentId,
                GiveBackPaymentRequest request,
                ISender sender,
                HttpContext context,
                CancellationToken cancellationToken) =>
                PlatformResults.Ok(
                    context,
                    await sender.Send(
                        new GiveBackPaymentCommand
                        {
                            PaymentIntentId = paymentIntentId,
                            Amount = request.Amount,
                            Note = request.Note,
                            IdempotencyKey = request.IdempotencyKey
                        },
                        cancellationToken)))
            .RequireAuthorization(FinancialAuthorizationPolicies.Member)
            .WithName("GiveBackPayment")
            .WithSummary("Gives back what another member paid the caller, in whole or in part.");
    }
}
