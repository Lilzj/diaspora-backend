using Diaspora.Modules.Guides.Application.Services;
using Diaspora.Modules.Guides.Domain.Analytics;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Identifiers;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Guides;

/// <summary>
/// A helpful vote can be taken back — 21 Dec 2026, PR 4a. There was no path until an erasure needed
/// one (owner's decision Q7: an erased member's helpful votes are deleted, like reactions): its count
/// comes off the guide's rollup and its analytics row together, and never below zero.
/// </summary>
public sealed class GuideVoteWithdrawalTests
{
    [Fact]
    public void Withdrawing_a_vote_takes_one_off_its_own_count_on_the_guide_and_the_analytics()
    {
        var guide = GuideLifecycleTests.Published();
        var analytics = GuideAnalytics.Create(GuideAnalyticsId.New(), guide.Id).Value;

        GuideEngagementService.ApplyVote(guide, analytics, 2, 1);

        GuideEngagementService.WithdrawVote(guide, analytics, GuideVoteKind.Helpful);

        guide.Engagement.HelpfulCount.Should().Be(1);
        guide.Engagement.NotHelpfulCount.Should().Be(1, "the other kind is not touched");
        analytics.HelpfulVotes.Should().Be(1);
        analytics.NotHelpfulVotes.Should().Be(1);

        GuideEngagementService.WithdrawVote(guide, analytics, GuideVoteKind.NotHelpful);

        guide.Engagement.NotHelpfulCount.Should().Be(0);
        analytics.NotHelpfulVotes.Should().Be(0);
    }

    [Fact]
    public void A_guide_without_an_analytics_row_still_loses_the_vote_and_no_count_goes_below_zero()
    {
        var guide = GuideLifecycleTests.Published();

        GuideEngagementService.WithdrawVote(guide, analytics: null, GuideVoteKind.Helpful);

        guide.Engagement.HelpfulCount.Should().Be(0);
    }
}
