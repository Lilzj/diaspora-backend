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

/// <summary>
/// What an approved check says about a member: whether verified-only content opens to them (23 Dec 2026), and where they
/// live (24 Dec 2026).
/// </summary>
public sealed class ApprovedCheckSignalTests
{
    /// <summary>
    /// Every approval counted as one about the person, and the country of any check as the one they live in, so a home
    /// abroad took its landlord with it. Null is a message written before Trust said which kinds verify somebody.
    /// </summary>
    [Theory]
    [InlineData("Country", true, SignalKind.Verification, SignalKind.Location)]
    [InlineData("Country", null, SignalKind.Verification, SignalKind.Location)]
    [InlineData("Identity", true, SignalKind.Verification)]
    [InlineData("Residence", false)]
    [InlineData("Phone", false)]
    [InlineData("Business", false)]
    [InlineData("HousingListing", false)]
    [InlineData("MarketplaceListing", false)]
    public async Task An_approval_records_what_it_says_about_the_person(
        string kind, bool? verifies, params SignalKind[] recorded) =>
        (await ApproveAsync(kind, verifies)).Select(signal => signal.Kind).Should().Equal(recorded);

    [Fact]
    public async Task Part_of_an_approval_records_nothing() =>
        (await ApproveAsync("Country", verifies: true, partial: true)).Should().BeEmpty();

    private static async Task<IReadOnlyList<SignalDraft>> ApproveAsync(
        string kind, bool? verifies, bool partial = false)
    {
        var recorded = new List<SignalDraft>();

        var signals = Substitute.For<ISignalStore>();
        signals.RecordAsync(Arg.Do<SignalDraft>(recorded.Add), Arg.Any<CancellationToken>()).Returns(true);
        signals.RecordManyAsync(Arg.Do<IReadOnlyList<SignalDraft>>(recorded.AddRange), Arg.Any<CancellationToken>())
            .Returns(0);

        var projector = new CandidateProjector(
            Substitute.For<IRecommendationCandidateRepository>(),
            Substitute.For<IPublisherBadgeRepository>(),
            Substitute.For<IGuidGenerator>(),
            Substitute.For<IErasedMemberCheck>());

        await new VerificationApprovedConsumer(projector, signals).Handle(
            new IntegrationEventNotification<VerificationApprovedIntegrationEvent>(
                new VerificationApprovedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Guid.NewGuid(),
                    VerificationType = kind,
                    TargetCountry = "MU",
                    Partial = partial,
                    VerifiesMember = verifies,
                    ApprovedAt = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero)
                }),
            CancellationToken.None);

        return recorded;
    }
}
