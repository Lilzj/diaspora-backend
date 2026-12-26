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
/// A subject whose publication is announced once comes back as it is now, however long it was away. Having been
/// away does not make it new.
/// </summary>
public sealed class CandidateReturnTests
{
    private static readonly DateTimeOffset Published = RecommendationTestData.Now.AddDays(-200);

    private readonly IRecommendationCandidateRepository _candidates =
        Substitute.For<IRecommendationCandidateRepository>();

    [Fact]
    public async Task What_people_thought_of_it_has_not_changed()
    {
        var reviewed = RecommendationTestData.Now.AddDays(-90);

        var candidate = RecommendationTestData.Candidate(
            RecommendationTargetType.Provider,
            title: "Before",
            popularity: 0.7m,
            quality: 0.9m,
            engagement: 12,
            publishedAt: Published);

        candidate.Schedule(sourceUpdatedAt: reviewed);
        candidate.Withdraw();

        _candidates
            .FindAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, Arg.Any<CancellationToken>())
            .Returns(candidate);

        await ReturnAsync(candidate.Target.TargetId);

        candidate.Should().BeEquivalentTo(new
        {
            Title = "After",
            CategoryKey = "childcare",
            CountryCode = "SN",
            IsActive = true,
            PopularityScore = 0.7m,
            QualityScore = 0.9m,
            EngagementCount = 12L,
            PublishedAt = Published,
            SourceUpdatedAt = reviewed
        });
    }

    [Fact]
    public async Task One_that_has_been_deleted_since_is_added_again()
    {
        var added = RecommendationTestData.Candidate(RecommendationTargetType.Provider, title: "After");

        _candidates
            .GetOrProjectAsync(
                added.Target.TargetType, added.Target.TargetId, "Providers", "After",
                Arg.Any<CancellationToken>())
            .Returns(added);

        await ReturnAsync(added.Target.TargetId);

        added.Should().BeEquivalentTo(new
        {
            Title = "After",
            CategoryKey = "childcare",
            CountryCode = "SN",
            IsActive = true,
            PopularityScore = 0.3m,
            QualityScore = 0.4m,
            PublishedAt = Published,
            SourceUpdatedAt = Published
        });

        _candidates.Received(1).Update(added);
    }

    private Task ReturnAsync(Guid targetId) =>
        new CandidateProjector(
                _candidates,
                Substitute.For<IPublisherBadgeRepository>(),
                Substitute.For<IGuidGenerator>(),
                Substitute.For<IErasedMemberCheck>())
            .ReturnAsync(new CandidateProjectionRequest
            {
                TargetType = RecommendationTargetType.Provider,
                TargetId = targetId,
                SourceModule = "Providers",
                Title = "After",
                CategoryKey = "childcare",
                CountryCode = "SN",
                PopularityScore = 0.3m,
                QualityScore = 0.4m,
                PublishedAt = Published,
                SourceUpdatedAt = Published
            });
}
