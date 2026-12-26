using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Recommendations.Application.Consumers.Trust;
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

/// <summary>When a withdrawn check stops a member being recommended verified-only content.</summary>
public sealed class WithdrawnCheckSignalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task A_withdrawal_that_leaves_the_member_verified_records_nothing() =>
        (await WithdrawAsync(ended: false)).Should().BeEmpty();

    /// <summary>Null is a message written before Trust said which, and counts as ending it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task A_withdrawal_that_may_have_ended_it_records_that_they_are_not(bool? ended)
    {
        var signal = (await WithdrawAsync(ended)).Should().ContainSingle().Subject;

        signal.Kind.Should().Be(SignalKind.Verification);
        signal.Key.Should().Be("unverified");
    }

    private static async Task<IReadOnlyList<SignalDraft>> WithdrawAsync(bool? ended)
    {
        var recorded = new List<SignalDraft>();

        var signals = Substitute.For<ISignalStore>();
        signals.RecordAsync(Arg.Do<SignalDraft>(recorded.Add), Arg.Any<CancellationToken>()).Returns(true);

        var projector = new CandidateProjector(
            Substitute.For<IRecommendationCandidateRepository>(),
            Substitute.For<IPublisherBadgeRepository>(),
            Substitute.For<IGuidGenerator>(),
            Substitute.For<IErasedMemberCheck>());

        await new VerificationRevokedConsumer(projector, signals).Handle(
            new IntegrationEventNotification<VerificationRevokedIntegrationEvent>(
                new VerificationRevokedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    VerificationType = "Identity",
                    Reason = "The passport was altered.",
                    RevokedAt = Now,
                    EndedMemberVerification = ended
                }),
            CancellationToken.None);

        return recorded;
    }
}
