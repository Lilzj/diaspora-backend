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

/// <summary>When an approved check opens verified-only content to a member — 23 Dec 2026.</summary>
public sealed class ApprovedCheckSignalTests
{
    [Fact]
    public async Task An_approval_records_that_they_are_verified_and_where() =>
        (await ApproveAsync(partial: false)).Select(signal => signal.Kind)
            .Should().Equal(SignalKind.Verification, SignalKind.Location);

    [Fact]
    public async Task Part_of_an_approval_records_nothing() =>
        (await ApproveAsync(partial: true)).Should().BeEmpty();

    private static async Task<IReadOnlyList<SignalDraft>> ApproveAsync(bool partial)
    {
        var recorded = new List<SignalDraft>();

        var signals = Substitute.For<ISignalStore>();
        signals.RecordAsync(Arg.Do<SignalDraft>(recorded.Add), Arg.Any<CancellationToken>()).Returns(true);
        signals.RecordManyAsync(Arg.Do<IReadOnlyList<SignalDraft>>(recorded.AddRange), Arg.Any<CancellationToken>())
            .Returns(0);

        var projector = new CandidateProjector(
            Substitute.For<IRecommendationCandidateRepository>(),
            Substitute.For<IGuidGenerator>(),
            Substitute.For<IErasedMemberCheck>());

        await new VerificationApprovedConsumer(projector, signals).Handle(
            new IntegrationEventNotification<VerificationApprovedIntegrationEvent>(
                new VerificationApprovedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    VerificationType = "Country",
                    TargetCountry = "MU",
                    Partial = partial,
                    ApprovedAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero)
                }),
            CancellationToken.None);

        return recorded;
    }
}
