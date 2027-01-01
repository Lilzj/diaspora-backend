using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Payments;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// What staff are asked to return, looked up by its payment.
/// <para>
/// Their own list shows the oldest few, and the classes of <see cref="PlacementCollection"/> share one database. A new
/// request is on that list while a class runs alone and is not once all of them run.
/// </para>
/// </summary>
internal static class WaitingRefunds
{
    public static Task<List<RefundRequest>> RefundsAskedForAsync(
        this PlacementWebApplicationFactory factory, params Guid[] payments)
    {
        var wanted = payments.Select(PaymentIntentId.From).ToList();

        return factory.ReadAsync(db => db.Set<RefundRequest>()
            .AsNoTracking()
            .Where(request => request.Status == RefundRequestStatus.Requested && wanted.Contains(request.PaymentIntentId))
            .ToListAsync());
    }
}
