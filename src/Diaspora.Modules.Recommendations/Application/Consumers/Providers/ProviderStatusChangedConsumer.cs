using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Providers;

/// <summary>
/// A provider's status moved.
/// <para>
/// <b>Providers publishes status transitions rather than a withdrawal contract, so this consumer has
/// to interpret the destination.</b> Suspended, closed and archived all mean "stop recommending
/// this"; active means the opposite. The list of stopping states is explicit rather than
/// exclusionary — a status this module does not recognise leaves the projection alone, because
/// guessing that an unfamiliar state means "hide" would silently empty the surface the first time
/// Providers adds one.
/// </para>
/// <para>
/// <b>Active brings it back (23 Dec 2026), because nothing else says so.</b> Providers announces a
/// publication once, so a suspension that is lifted arrives only here. A provider that was away for so long
/// that its candidate has been deleted is added again from what the message says of it (24 Dec 2026).
/// </para>
/// </summary>
public sealed class ProviderStatusChangedConsumer
    : RecommendationEventConsumer<ProviderStatusChangedIntegrationEvent>
{
    /// <summary>States that stop a provider being recommended. Explicit — see the class summary.</summary>
    private static readonly string[] WithdrawnStates =
        ["suspended", "closed", "archived", "removed", "unpublished", "draft"];

    /// <summary>The state in which people find a provider by searching.</summary>
    private const string ActiveState = "active";

    public ProviderStatusChangedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Providers;

    protected override async Task HandleAsync(
        ProviderStatusChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var status = integrationEvent.CurrentStatus.Trim().ToLowerInvariant();

        if (WithdrawnStates.Contains(status))
        {
            await Projector.WithdrawAsync(
                RecommendationTargetType.Provider, integrationEvent.ProviderId, cancellationToken);
        }
        else if (status == ActiveState)
        {
            await BringBackAsync(integrationEvent, cancellationToken);
        }
    }

    private Task BringBackAsync(
        ProviderStatusChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        integrationEvent.Name is not { } name

            // From before 24 Dec 2026. It says that the provider is back and not what it is called.
            ? Projector.ReinstateAsync(
                RecommendationTargetType.Provider, integrationEvent.ProviderId, cancellationToken)
            : Projector.ReturnAsync(
                new CandidateProjectionRequest
                {
                    TargetType = RecommendationTargetType.Provider,
                    TargetId = integrationEvent.ProviderId,
                    SourceModule = SourceModule,
                    Title = name,
                    CategoryKey = ProviderCandidateMap.CategoryKey(
                        integrationEvent.CategoryKey, integrationEvent.CategoryId),
                    CountryCode = integrationEvent.CountryCode,
                    OwnerUserId = integrationEvent.OwnerUserId is { } owner ? UserId.From(owner) : null,
                    PopularityScore = Jobs.JobPublishedConsumer.InitialPopularity,
                    QualityScore = ProviderCandidateMap.InitialQuality,
                    Visibility = ProviderCandidateMap.Visibility(integrationEvent.Visibility),

                    // The day it was first published. Being away does not make it new.
                    PublishedAt = integrationEvent.PublishedAt,
                    SourceUpdatedAt = integrationEvent.PublishedAt,
                    Attributes = Attributes(
                        InterestKind.Tag,
                        integrationEvent.ProviderType is { } type ? [type] : null),
                    ReplaceAttributes = true
                },
                cancellationToken);
}
