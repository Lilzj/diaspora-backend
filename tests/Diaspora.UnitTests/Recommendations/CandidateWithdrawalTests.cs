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
/// What is taken down is kept for a while in case it comes back, and what an erased member had published will
/// not. A candidate that has gone is made again only by an event that says what it is called.
/// </summary>
public sealed class CandidateWithdrawalTests
{
    private static readonly UserId Owner = UserId.From(Guid.NewGuid());

    private readonly IRecommendationCandidateRepository _candidates =
        Substitute.For<IRecommendationCandidateRepository>();

    private readonly IErasedMemberCheck _erased = Substitute.For<IErasedMemberCheck>();

    [Fact]
    public async Task What_a_member_takes_down_is_kept_in_case_it_comes_back()
    {
        var candidate = Suggested(Owner);

        await TakeDownAsync(candidate);

        candidate.IsActive.Should().BeFalse();
        _candidates.Received(1).Update(candidate);
        _candidates.DidNotReceiveWithAnyArgs().Purge(candidate);
    }

    [Fact]
    public async Task What_an_erased_member_had_published_is_deleted_when_it_comes_down()
    {
        var candidate = Suggested(Owner);

        _erased.IsErasedAsync(Owner.Value, Arg.Any<CancellationToken>()).Returns(true);

        await TakeDownAsync(candidate);

        _candidates.Received(1).Purge(candidate);
        _candidates.DidNotReceiveWithAnyArgs().Update(candidate);
    }

    [Fact]
    public async Task What_belongs_to_nobody_is_kept_as_well()
    {
        var candidate = Suggested(owner: null);

        _erased.IsErasedAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>()).Returns(true);

        await TakeDownAsync(candidate);

        candidate.IsActive.Should().BeFalse();
        _candidates.DidNotReceiveWithAnyArgs().Purge(candidate);
    }

    [Fact]
    public async Task An_event_without_a_title_makes_no_candidate()
    {
        var made = await Projector().ProjectAsync(ReadOften(Guid.NewGuid()));

        made.Should().BeNull();

        await _candidates.DidNotReceiveWithAnyArgs().GetOrProjectAsync(
            RecommendationTargetType.Guide, Guid.Empty, string.Empty, string.Empty);
    }

    [Fact]
    public async Task An_event_without_a_title_refreshes_the_candidate_that_is_there()
    {
        var candidate = Suggested(Owner);

        _candidates
            .GetOrProjectAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, "Guides", string.Empty,
                Arg.Any<CancellationToken>())
            .Returns(candidate);

        var refreshed = await Projector().ProjectAsync(ReadOften(candidate.Target.TargetId));

        refreshed.Should().BeSameAs(candidate);
        candidate.EngagementCount.Should().Be(5_000);
        candidate.Title.Should().Be("A guide");
    }

    private RecommendationCandidate Suggested(UserId? owner)
    {
        var candidate = RecommendationTestData.Candidate(RecommendationTargetType.Guide, owner: owner);

        _candidates
            .FindAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, Arg.Any<CancellationToken>())
            .Returns(candidate);

        return candidate;
    }

    private static CandidateProjectionRequest ReadOften(Guid guideId) =>
        new()
        {
            TargetType = RecommendationTargetType.Guide,
            TargetId = guideId,
            SourceModule = "Guides",
            EngagementCount = 5_000
        };

    private Task TakeDownAsync(RecommendationCandidate candidate) =>
        Projector().WithdrawAsync(candidate.Target.TargetType, candidate.Target.TargetId);

    private CandidateProjector Projector() =>
        new(_candidates, Substitute.For<IPublisherBadgeRepository>(), Substitute.For<IGuidGenerator>(), _erased);
}
