using Diaspora.Modules.Recommendations.Application.Projection;
using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Recommendations.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Recommendations;

/// <summary>
/// An edit corrects what a subject is called and when it ends, and nothing else. That it was edited does not
/// say that anybody may find it, nor that it is new.
/// </summary>
public sealed class CandidateCorrectionTests
{
    private static readonly DateTimeOffset Published = RecommendationTestData.Now.AddDays(-30);
    private static readonly DateTimeOffset Ends = RecommendationTestData.Now.AddDays(2);

    private readonly IRecommendationCandidateRepository _candidates =
        Substitute.For<IRecommendationCandidateRepository>();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_subject_that_is_edited_stays_as_findable_and_as_old_as_it_was(bool isActive)
    {
        var candidate = RecommendationTestData.Candidate(
            RecommendationTargetType.Event, title: "Before", publishedAt: Published, expiresAt: Ends.AddDays(7));

        if (!isActive)
        {
            candidate.Withdraw();
        }

        _candidates
            .FindAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, Arg.Any<CancellationToken>())
            .Returns(candidate);

        await CorrectAsync(candidate.Target.TargetId);

        candidate.Should().BeEquivalentTo(new
        {
            Title = "After",
            Slug = "after",
            ExpiresAt = Ends,
            PublishedAt = Published,
            SourceUpdatedAt = Published,
            IsActive = isActive
        });
    }

    [Fact]
    public async Task A_subject_that_was_never_published_is_not_added()
    {
        var targetId = Guid.NewGuid();

        await CorrectAsync(targetId);

        await _candidates.DidNotReceiveWithAnyArgs().GetOrProjectAsync(
            RecommendationTargetType.Event, targetId, string.Empty, string.Empty);
    }

    private Task CorrectAsync(Guid targetId) =>
        new CandidateProjector(
                _candidates, Substitute.For<IGuidGenerator>(), Substitute.For<IErasedMemberCheck>())
            .CorrectAsync(RecommendationTargetType.Event, targetId, "After", "after", Ends);
}
