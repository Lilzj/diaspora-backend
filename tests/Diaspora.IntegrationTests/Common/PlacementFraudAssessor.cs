using System.Collections.Concurrent;
using Diaspora.Modules.Financial.Extensibility.Fraud;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// Refuses what somebody pays once a test says so. The assessor that runs in production only ever asks for a second look,
/// so without this one no test can tell whether a refusal is listened to.
/// </summary>
public sealed class PlacementFraudAssessor : IFraudAssessor
{
    private readonly ConcurrentDictionary<Guid, bool> _refused = new();

    public string Name => "placement-tests";

    public void Refuse(Guid payer) => _refused[payer] = true;

    public Task<FraudAssessment> AssessAsync(FraudContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        return Task.FromResult(_refused.ContainsKey(context.PayerUserId)
            ? FraudAssessment.Refuse(100, "A test refuses this payer.")
            : FraudAssessment.Allow());
    }
}
