using Diaspora.Contracts.Financial.V1.Payments;
using Diaspora.SharedKernel.Results;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Something that is there when a payment begins and gone once the money has moved. Between two real requests that is a
/// matter of milliseconds, which no test can hit on purpose. It goes by a kind that nothing else is paid for under.
/// </summary>
public sealed class SoldMeanwhileSource : IPayableSubjectSource
{
    public const string Kind = "Job";

    /// <summary>Whoever would be paid.</summary>
    public Guid Seller { get; set; }

    public string SubjectType => Kind;

    public Task<PayableSubject?> DescribeAsync(Guid subjectId, CancellationToken cancellationToken = default) =>
        Task.FromResult<PayableSubject?>(
            new PayableSubject(Seller, "Bicycle", new PayablePrice(7_500m, "MUR"), PayableStanding.Open));

    public Task<Result> SettleAsync(SubjectPayment payment, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result.Failure(Error.Conflict("tests.sold", "Somebody else has it.")));
}
