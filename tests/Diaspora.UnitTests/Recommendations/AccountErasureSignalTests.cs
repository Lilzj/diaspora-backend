using Diaspora.Application.Abstractions;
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

    [Fact]
    public async Task Any_other_move_still_records_whether_onboarding_is_finished()
    {
        var recorded = await ConsumeAsync("AccountDisabled", "Disabled");

        recorded.Should().ContainSingle().Which.Kind.Should().Be(SignalKind.Onboarding);
    }

    private static async Task<List<SignalDraft>> ConsumeAsync(string reason, string toState)
    {
        var recorded = new List<SignalDraft>();

        var signals = Substitute.For<ISignalStore>();
        signals.RecordAsync(Arg.Do<SignalDraft>(recorded.Add), Arg.Any<CancellationToken>()).Returns(true);

        var consumer = new UserAccessStateChangedConsumer(
            new CandidateProjector(
                Substitute.For<IRecommendationCandidateRepository>(),
                Substitute.For<IGuidGenerator>(),
                Substitute.For<IErasedMemberCheck>()),
            signals);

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
