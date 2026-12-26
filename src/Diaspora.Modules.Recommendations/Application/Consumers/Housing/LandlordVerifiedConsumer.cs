using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Housing;

/// <summary>
/// The check on a landlord was approved, or stands no longer. Everything they let says so.
/// <para>
/// <b>A home has a check of its own, which is not this one.</b> The same message carries it, and names the home. It is
/// left alone in both directions: a suggestion says who stands behind something, as a page of search results does,
/// and a title deed says nothing about how a landlord was checked. The home's own page shows both.
/// </para>
/// </summary>
public sealed class LandlordVerifiedConsumer : RecommendationEventConsumer<LandlordVerifiedIntegrationEvent>
{
    public LandlordVerifiedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Housing;

    protected override Task HandleAsync(
        LandlordVerifiedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        return integrationEvent.ListingId is not null
            ? Task.CompletedTask
            : Projector.VouchAsync(
                integrationEvent.LandlordId,
                integrationEvent.IsVerified,
                integrationEvent.OccurredAt,
                cancellationToken);
    }
}
