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
/// An edit corrects what a card shows and nothing else. That a subject was edited does not say that anybody may
/// find it, nor that it is new.
/// </summary>
public sealed class CandidateCorrectionTests
{
    private static readonly DateTimeOffset Published = RecommendationTestData.Now.AddDays(-30);
    private static readonly DateTimeOffset Ends = RecommendationTestData.Now.AddDays(2);

    private static readonly UserId Owner = UserId.From(Guid.NewGuid());

    private static readonly CandidateCard Before = new()
    {
        Title = "Before",
        Summary = "What it was about.",
        Slug = "before",
        MediaReference = Guid.NewGuid().ToString(),
        CategoryKey = "music",
        LanguageCode = "en",
        CountryCode = "MU",
        RegionName = "Port Louis",
        CityName = "Port Louis",
        NeighborhoodName = "Caudan",
        ExpiresAt = Ends.AddDays(7)
    };

    private readonly IRecommendationCandidateRepository _candidates =
        Substitute.For<IRecommendationCandidateRepository>();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_subject_that_is_edited_stays_as_findable_and_as_old_as_it_was(bool isActive)
    {
        var candidate = Suggested(isActive);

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
    public async Task What_an_edit_does_not_say_is_left_as_it_was()
    {
        var candidate = Suggested(isActive: true);

        await Projector().CorrectAsync(
            RecommendationTargetType.Event, candidate.Target.TargetId, languageCode: "FR");

        Shown(candidate).Should().BeEquivalentTo(Before with { LanguageCode = "fr" });
    }

    /// <summary>A picture that was taken down is not there any more, and neither is an end that was lifted.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edit_that_says_all_of_a_card_replaces_it_and_nothing_else(bool isActive)
    {
        var candidate = Suggested(isActive);
        var after = new CandidateCard { Title = "After", Slug = "after", CountryCode = "SN", CityName = "Dakar" };

        await Projector().RewriteAsync(RecommendationTargetType.Event, candidate.Target.TargetId, after);

        Shown(candidate).Should().BeEquivalentTo(after);

        candidate.Should().BeEquivalentTo(new
        {
            PublishedAt = Published,
            SourceUpdatedAt = Published,
            IsActive = isActive,
            OwnerUserId = Owner,
            PopularityScore = 0.7m,
            QualityScore = 0.9m,
            EngagementCount = 12L
        });

        candidate.Attributes.Should().ContainSingle();
    }

    /// <summary>A language that is no longer spoken there is not something to be found by any more.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_edit_that_says_what_a_subject_is_matched_by_replaces_that_as_well(bool isActive)
    {
        var candidate = Suggested(isActive);
        var after = Before with { Title = "After" };

        await Projector().RewriteAsync(
            RecommendationTargetType.Event,
            candidate.Target.TargetId,
            after,
            [
                (InterestKind.Language, "Wolof"),
                (InterestKind.Language, " wolof "),
                (InterestKind.Language, " "),
                (InterestKind.Tag, "sabar")
            ]);

        Shown(candidate).Should().BeEquivalentTo(after);
        candidate.Attributes.Select(attribute => (attribute.Kind, attribute.Key))
            .Should().BeEquivalentTo([(InterestKind.Language, "wolof"), (InterestKind.Tag, "sabar")]);
        candidate.Should().BeEquivalentTo(
            new { PublishedAt = Published, SourceUpdatedAt = Published, IsActive = isActive });
    }

    [Theory]
    [InlineData("4f0a5a52-7c1f-4a53-9d0c-6b1f6a1f2f10", true)]
    [InlineData("4f0a5a52-7c1f-4a53-9d0c-6b1f6a1f2f10", false)]
    [InlineData(null, true)]
    [InlineData(null, false)]
    public async Task Another_picture_or_none_changes_nothing_else(string? picture, bool isActive)
    {
        var candidate = Suggested(isActive);

        await Projector().ChangePictureAsync(
            RecommendationTargetType.Event, candidate.Target.TargetId, picture);

        Shown(candidate).Should().BeEquivalentTo(Before with { MediaReference = picture });
        candidate.Attributes.Should().ContainSingle();
        candidate.Should().BeEquivalentTo(
            new { PublishedAt = Published, SourceUpdatedAt = Published, IsActive = isActive });
    }

    /// <summary>A home, a listing, a job or an event can be in a place with a name of 200 characters.</summary>
    [Fact]
    public async Task A_place_with_a_longer_name_than_there_is_room_for_is_cut_short()
    {
        var candidate = Suggested(isActive: true);
        var name = new string('x', 200);

        await Projector().RewriteAsync(
            RecommendationTargetType.Event,
            candidate.Target.TargetId,
            Before with { RegionName = name, CityName = name, NeighborhoodName = name });

        new[] { candidate.RegionName, candidate.CityName, candidate.NeighborhoodName }
            .Should().AllBe(new string('x', 128));
    }

    [Fact]
    public async Task A_subject_that_was_never_published_is_not_added()
    {
        var targetId = Guid.NewGuid();

        await CorrectAsync(targetId);
        await Projector().RewriteAsync(RecommendationTargetType.Event, targetId, Before);
        await Projector().RewriteAsync(RecommendationTargetType.Event, targetId, Before, []);
        await Projector().ChangePictureAsync(RecommendationTargetType.Event, targetId, Before.MediaReference);

        await _candidates.DidNotReceiveWithAnyArgs().GetOrProjectAsync(
            RecommendationTargetType.Event, targetId, string.Empty, string.Empty);
    }

    private RecommendationCandidate Suggested(bool isActive)
    {
        var candidate = RecommendationTestData.Candidate(
            RecommendationTargetType.Event,
            popularity: 0.7m,
            quality: 0.9m,
            engagement: 12,
            owner: Owner,
            publishedAt: Published,
            attributes: [(InterestKind.Tag, "jazz")]);

        candidate.Rewrite(Before);

        if (!isActive)
        {
            candidate.Withdraw();
        }

        _candidates
            .FindAsync(
                candidate.Target.TargetType, candidate.Target.TargetId, Arg.Any<CancellationToken>())
            .Returns(candidate);

        return candidate;
    }

    private static CandidateCard Shown(RecommendationCandidate candidate) =>
        new()
        {
            Title = candidate.Title,
            Summary = candidate.Summary,
            Slug = candidate.Slug,
            MediaReference = candidate.MediaReference,
            CategoryKey = candidate.CategoryKey,
            LanguageCode = candidate.LanguageCode,
            CountryCode = candidate.CountryCode,
            RegionName = candidate.RegionName,
            CityName = candidate.CityName,
            NeighborhoodName = candidate.NeighborhoodName,
            ExpiresAt = candidate.ExpiresAt
        };

    private Task CorrectAsync(Guid targetId) =>
        Projector().CorrectAsync(
            RecommendationTargetType.Event, targetId, title: "After", slug: "after", expiresAt: Ends);

    private CandidateProjector Projector() =>
        new(_candidates,
            Substitute.For<IPublisherBadgeRepository>(),
            Substitute.For<IGuidGenerator>(),
            Substitute.For<IErasedMemberCheck>());
}
