using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Domain.ValueObjects;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Trust;

/// <summary>
/// The Trust Engine verified somebody.
/// <para>
/// <b>Changes what a member may be recommended, not just how they are ranked.</b> The
/// trust-restriction policy excludes verified-only content for an unverified member, so this event
/// is what opens a part of the platform rather than merely improving its ordering.
/// </para>
/// <para>
/// <b>Only an approval that verifies the member does that (24 Dec 2026).</b> One for a home or a business is about
/// something they run, and its withdrawal says nothing about them either. Null is a message from before Trust said
/// which, and counts as verifying them.
/// </para>
/// <para>
/// <b>Approving part of a claim records nothing.</b> It gives the member nothing until the rest is
/// approved, so it opens no verified-only content and says nothing about where they live.
/// </para>
/// <para>
/// The target country is recorded as a location signal. Somebody who verified their residency in a
/// country is, by that act, telling the platform where they are — often more reliably than the
/// registration form did. Every other kind of check names a country for a reason of its own: that of a home is
/// where the home is.
/// </para>
/// </summary>
public sealed class VerificationApprovedConsumer
    : RecommendationEventConsumer<VerificationApprovedIntegrationEvent>
{
    private const string CountryVerificationType = "Country";

    public VerificationApprovedConsumer(CandidateProjector projector, ISignalStore signals)
        : base(projector, signals) { }

    protected override SignalSource Source => SignalSource.Trust;

    protected override Task HandleAsync(
        VerificationApprovedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent.Partial)
        {
            return Task.CompletedTask;
        }

        var userId = UserId.From(integrationEvent.UserId);
        var drafts = new List<SignalDraft>(2);

        if (integrationEvent.VerifiesMember != false)
        {
            drafts.Add(Signal(userId, SignalKind.Verification, integrationEvent.OccurredAt, key: "verified"));
        }

        if (string.Equals(integrationEvent.VerificationType, CountryVerificationType, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(integrationEvent.TargetCountry))
        {
            drafts.Add(Signal(
                userId,
                SignalKind.Location,
                integrationEvent.OccurredAt,
                context: SignalContext.Create(integrationEvent.TargetCountry)));
        }

        return RecordAsync(drafts, cancellationToken);
    }
}
