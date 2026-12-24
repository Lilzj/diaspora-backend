using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Recommendations.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Recommendations;

/// <summary>
/// A subject changing hands changes whose it is and nothing else.
/// </summary>
public sealed class CandidateOwnerTests
{
    private static readonly UserId Before = UserId.From(Guid.NewGuid());
    private static readonly UserId After = UserId.From(Guid.NewGuid());

    private readonly IRecommendationCandidateRepository _candidates =
        Substitute.For<IRecommendationCandidateRepository>();

    [Fact]
    public async Task A_withdrawn_subject_that_changes_hands_stays_withdrawn()
    {
        var candidate = RecommendationTestData.Candidate(
            RecommendationTargetType.Organization, owner: Before);

        candidate.Withdraw();

        _candidates
            .FindAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, Arg.Any<CancellationToken>())
            .Returns(candidate);

        await HandOnAsync(candidate.Target.TargetId);

        candidate.OwnerUserId.Should().Be(After);
        candidate.IsActive.Should().BeFalse("nobody published it again");
    }

    [Fact]
    public async Task A_subject_that_was_never_published_is_not_added()
    {
        var targetId = Guid.NewGuid();

        await HandOnAsync(targetId);

        await _candidates.DidNotReceiveWithAnyArgs().GetOrProjectAsync(
            RecommendationTargetType.Organization, targetId, string.Empty, string.Empty);
    }

    private Task HandOnAsync(Guid targetId) =>
        new CandidateProjector(
                _candidates,
                Substitute.For<IPublisherBadgeRepository>(),
                Substitute.For<IGuidGenerator>(),
                Substitute.For<IErasedMemberCheck>())
            .ChangeOwnerAsync(RecommendationTargetType.Organization, targetId, After);
}
