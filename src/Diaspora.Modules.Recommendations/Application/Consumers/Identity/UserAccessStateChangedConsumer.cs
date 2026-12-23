using Diaspora.Contracts.Identity.V1;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Identity;

/// <summary>
/// A member's account state moved.
/// <para>
/// <b>Recorded as one more thing known about them.</b> Enough of those take a new member off the first page
/// that everybody starts with. The record is in their download too, so what it says has to be true.
/// </para>
/// <para>
/// <b>Not how this module learns whether they have finished joining.</b> That is asked of Identity whenever it
/// matters (<see cref="IMemberOnboarding"/>), here included. Until 23 Dec 2026 this compared the new state with
/// a name that no state has, and took "no match" for "not finished": every member was recorded as still
/// joining, and nothing failed.
/// </para>
/// </summary>
public sealed class UserAccessStateChangedConsumer
    : RecommendationEventConsumer<UserAccessStateChangedIntegrationEvent>
{
    private readonly IMemberOnboarding _onboarding;

    public UserAccessStateChangedConsumer(
        CandidateProjector projector, ISignalStore signals, IMemberOnboarding onboarding)
        : base(projector, signals)
    {
        _onboarding = onboarding;
    }

    protected override SignalSource Source => SignalSource.Identity;

    protected override async Task HandleAsync(
        UserAccessStateChangedIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        // The erasure that closed this account has already removed what this module held about the
        // member (21 Dec 2026); a signal recorded now would be the first thing held about nobody.
        if (string.Equals(
                integrationEvent.Reason,
                UserAccessStateChangedIntegrationEvent.AccountErasedReason,
                StringComparison.Ordinal))
        {
            return;
        }

        var hasCompleted = await _onboarding.HasCompletedAsync(integrationEvent.UserId, cancellationToken);

        await RecordAsync(
            Signal(
                UserId.From(integrationEvent.UserId),
                SignalKind.Onboarding,
                integrationEvent.OccurredAt,
                key: hasCompleted ? "complete" : "incomplete"),
            cancellationToken);
    }
}
