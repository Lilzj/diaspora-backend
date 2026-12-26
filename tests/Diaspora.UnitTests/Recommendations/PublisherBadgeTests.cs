using Diaspora.Modules.Recommendations.Domain.Candidates;
using Diaspora.Modules.Recommendations.Domain.Enums;
using Diaspora.UnitTests.Recommendations.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Recommendations;

/// <summary>
/// A suggestion says that whoever published it is verified while the check stands. The badge follows the newest
/// message, and how good the suggestion is thought to be follows the badge.
/// </summary>
public sealed class PublisherBadgeTests
{
    private static readonly DateTimeOffset Noon = RecommendationTestData.Now;

    [Theory]
    [InlineData(-1, true)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    public void The_newest_message_decides_and_not_the_last_to_arrive(int minutesLater, bool stillVerified)
    {
        var badge = PublisherBadge.For(Guid.NewGuid());
        badge.Hear(isVerified: true, Noon);

        badge.Hear(isVerified: false, Noon.AddMinutes(minutesLater));

        badge.IsVerified.Should().Be(stillVerified);
        badge.SaidAt.Should().Be(Noon.AddMinutes(Math.Max(0, minutesLater)));
    }

    /// <summary>A score that stayed behind would be called "highly rated", and nobody has rated it.</summary>
    [Theory]
    [InlineData(RecommendationTargetType.HousingListing, 0.8, 0.3)]
    [InlineData(RecommendationTargetType.MarketplaceListing, 0.7, 0.35)]
    [InlineData(RecommendationTargetType.Organization, 0.75, 0.4)]
    [InlineData(RecommendationTargetType.Job, 0.7, 0.4)]
    [InlineData(RecommendationTargetType.Event, 0.7, 0.4)]
    public void The_score_moves_with_the_badge(RecommendationTargetType kind, double verified, double unverified)
    {
        var candidate = RecommendationTestData.Candidate(kind);

        candidate.Vouch(true);
        (candidate.IsVerified, candidate.QualityScore).Should().Be((true, (decimal)verified));

        candidate.Vouch(false);
        (candidate.IsVerified, candidate.QualityScore).Should().Be((false, (decimal)unverified));
    }

    [Fact]
    public void Nobody_vouches_for_what_no_check_is_about()
    {
        var guide = RecommendationTestData.Candidate(RecommendationTargetType.Guide);

        guide.Invoking(candidate => candidate.Vouch(true)).Should().Throw<InvalidOperationException>();
    }
}
