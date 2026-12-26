using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Identity.V1;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Modules.Recommendations.Application.Consumers.Identity;
using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Modules.Recommendations.Extensibility.Signals;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Recommendations;

/// <summary>
/// The access-state move that closes an erased account records nothing — 21 Dec 2026. The erasure
/// had already removed what this module held about the member; an onboarding signal written after it
/// would be the first thing held about nobody.
/// </summary>
public sealed class AccountErasureSignalTests
{
    private static readonly Guid Member = Guid.Parse("55555555-5555-5555-5555-555555555555");

    [Fact]
    public async Task The_erasure_records_no_signal()
    {
        var recorded = await ConsumeAsync(UserAccessStateChangedIntegrationEvent.AccountErasedReason, "Disabled");

        recorded.Should().BeEmpty();
    }

    /// <summary>What Identity answers, whatever the new state is called (23 Dec 2026).</summary>
    [Theory]
    [InlineData(true, "complete")]
    [InlineData(false, "incomplete")]
    public async Task Any_other_move_still_records_whether_onboarding_is_finished(bool hasCompleted, string key)
    {
        var recorded = await ConsumeAsync("AccountDisabled", "Disabled", hasCompleted);

        var signal = recorded.Should().ContainSingle().Subject;
        signal.Kind.Should().Be(SignalKind.Onboarding);
        signal.Key.Should().Be(key);
    }

    private static async Task<List<SignalDraft>> ConsumeAsync(
        string reason, string toState, bool hasCompleted = true)
    {
        var recorded = new List<SignalDraft>();

        var signals = Substitute.For<ISignalStore>();
        signals.RecordAsync(Arg.Do<SignalDraft>(recorded.Add), Arg.Any<CancellationToken>()).Returns(true);

        var onboarding = Substitute.For<IMemberOnboarding>();
        onboarding.HasCompletedAsync(Member, Arg.Any<CancellationToken>()).Returns(hasCompleted);

        var consumer = new UserAccessStateChangedConsumer(
            new CandidateProjector(
                Substitute.For<IRecommendationCandidateRepository>(),
                Substitute.For<IPublisherBadgeRepository>(),
                Substitute.For<IGuidGenerator>(),
                Substitute.For<IErasedMemberCheck>()),
            signals,
            onboarding);

        await consumer.Handle(
            new IntegrationEventNotification<UserAccessStateChangedIntegrationEvent>(new()
            {
                UserId = Member,
                FromState = "Verified",
                ToState = toState,
                Reason = reason
            }),
            CancellationToken.None);

        return recorded;
    }
}
