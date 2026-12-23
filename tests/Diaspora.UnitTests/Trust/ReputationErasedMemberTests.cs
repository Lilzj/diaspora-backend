using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Extensibility;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Messaging;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// Trust writes nothing about an erased member — 21 Dec 2026.
/// <para>
/// An erasure makes the other modules publish — every post, guide and listing it removes is an event — and
/// Trust answers events with reputation. Both doors into the ledger, the reversal, and the provisioner every
/// consumer calls first now ask whether the member was erased. Each test here runs the same call for a
/// member who was not, so what stops the write is the check and nothing else. The suite over the outbox
/// (<c>NothingRecreatedAfterErasureTests</c>) shows the whole path writing nothing; these show each guard
/// on its own, because behind the provisioner's a missing scoring guard would fail its save rather than
/// write — nothing stored either way, and a consumer failing on every delivery.
/// </para>
/// </summary>
public sealed class ReputationErasedMemberTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static readonly UserId Author = UserId.From(Guid.Parse("e5a1c3d7-2b4f-4e6a-8c9d-0f1e2d3c4b5a"));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Scoring_an_erased_member_is_skipped_and_touches_nothing(bool erased)
    {
        var harness = new Harness(erased);

        var outcome = await harness.Service.ScoreAsync(
            Author, ReputationActions.CommentWritten, ReputationAwardKey.Comment(Guid.NewGuid()));

        if (!erased)
        {
            outcome.WasApplied.Should().BeTrue("the same comment scores for a member who is still here");

            return;
        }

        outcome.WasApplied.Should().BeFalse();
        outcome.SkipReason.Should().Be(ReputationService.ErasedMemberReason);
        harness.Profile.Events.Should().BeEmpty();
        await harness.Reputations.DidNotReceiveWithAnyArgs().GetByUserAsync(default!, default);
        await harness.Events.DidNotReceiveWithAnyArgs().PublishAsync(default!, default);
    }

    /// <summary>
    /// An award for an action no rule prices — the approval awards a decision hands over — goes into the
    /// ledger directly; one a rule prices is routed through <c>ScoreAsync</c> and its guard. The direct door
    /// is the one this tests: a first version awarded a priced action, which <c>ScoreAsync</c>'s guard
    /// stopped, so it passed with this door's own guard removed.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_award_for_an_erased_member_is_skipped_too(bool erased)
    {
        var harness = new Harness(erased);
        var award = ReputationAward.Of("ApprovalAward", ReputationDimension.trust, 25);

        harness.Rules.For(award.ActionType).Should().BeNull("an award no rule prices takes the direct door");

        var outcome = await harness.Service.ApplyAwardAsync(
            Author, award, ReputationAwardKey.Comment(Guid.NewGuid()));

        outcome.WasApplied.Should().Be(!erased);
        harness.Profile.Events.Should().HaveCount(erased ? 0 : 1);

        if (erased)
        {
            outcome.SkipReason.Should().Be(ReputationService.ErasedMemberReason);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_reversal_leaves_an_erased_members_reputation_alone(bool erased)
    {
        var harness = new Harness(erased);
        var key = ReputationAwardKey.Comment(Guid.NewGuid());

        harness.Profile.Apply(
            ReputationAward.Of(ReputationActions.CommentWritten, ReputationDimension.contribution, 2),
            "comment", "c-1", null, Now.AddDays(-1), key);

        var reversed = await harness.Service.ReverseAwardsAsync(Author, [key], "Removed.");

        reversed.Should().Be(erased ? 0 : 1);
        harness.Profile.Events.Should().HaveCount(erased ? 1 : 2, "a reversal is a row of its own");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_provisioner_answers_an_erased_member_with_profiles_it_never_stores(bool erased)
    {
        var profiles = Substitute.For<ITrustProfileRepository>();
        var reputations = Substitute.For<IReputationProfileRepository>();
        var timeline = Substitute.For<ITrustEventRepository>();

        var provisioner = new TrustProfileProvisioner(
            profiles, reputations, timeline, Members(erased), Clock());

        var profile = await provisioner.GetOrCreateAsync(Author);
        var reputation = await provisioner.GetOrCreateReputationAsync(Author);

        profile.UserId.Should().Be(Author, "a caller reading the answer sees a member on nothing");
        reputation.UserId.Should().Be(Author);

        var stored = erased ? 0 : 1;
        await profiles.ReceivedWithAnyArgs(stored).AddAsync(default!, default);
        await reputations.ReceivedWithAnyArgs(stored).AddAsync(default!, default);
        await timeline.ReceivedWithAnyArgs(stored).AddAsync(default!, default);
    }

    /// <summary>
    /// An erasure leaves one kind of profile standing: one that records a finding against its member (23 Dec 2026).
    /// Whoever asks for it means to write to it, so once the member has gone they are given the stand-in instead.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task What_an_erasure_left_of_a_profile_is_not_handed_out_to_be_written_to(bool erased)
    {
        var kept = TrustProfile.Open(Author, Now.AddDays(-90));
        kept.Suspend("Three strikes.", Now.AddDays(-2));

        var profiles = Substitute.For<ITrustProfileRepository>();
        profiles.GetByUserAsync(Author, Arg.Any<CancellationToken>()).Returns(kept);

        var answered = await Provisioner(profiles, Members(erased)).GetOrCreateAsync(Author);

        ReferenceEquals(answered, kept).Should().Be(!erased, "somebody suspended and still here has their own profile");
        await profiles.DidNotReceiveWithAnyArgs().AddAsync(default!, default);
    }

    /// <summary>Every reward, badge and vote asks for a profile, so nobody else pays for that question.</summary>
    [Fact]
    public async Task A_profile_with_nothing_against_it_is_answered_without_asking_who_was_erased()
    {
        var members = Members(erased: false);
        var profiles = Substitute.For<ITrustProfileRepository>();
        profiles.GetByUserAsync(Author, Arg.Any<CancellationToken>())
            .Returns(TrustProfile.Open(Author, Now.AddDays(-90)));

        await Provisioner(profiles, members).GetOrCreateAsync(Author);

        members.Asked.Should().Be(0);
    }

    private static TrustProfileProvisioner Provisioner(ITrustProfileRepository profiles, FakeErasedMembers members) =>
        new(
            profiles,
            Substitute.For<IReputationProfileRepository>(),
            Substitute.For<ITrustEventRepository>(),
            members,
            Clock());

    private static FakeErasedMembers Members(bool erased) =>
        erased ? new FakeErasedMembers(Author.Value) : new FakeErasedMembers();

    private static IClock Clock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        return clock;
    }

    private sealed class Harness
    {
        public Harness(bool erased)
        {
            Profile = ReputationProfile.Open(Author, Now.AddDays(-30));

            Reputations = Substitute.For<IReputationProfileRepository>();
            Reputations.GetByUserAsync(Author, Arg.Any<CancellationToken>()).Returns(Profile);
            Reputations.GetByIdAsync(Profile.Id, Arg.Any<CancellationToken>()).Returns(Profile);
            Reputations
                .HasAwardAsync(Author, Arg.Any<ReputationAwardKey>(), Arg.Any<CancellationToken>())
                .Returns(call => Profile.Events.Any(
                    recorded => recorded.AwardKey == call.Arg<ReputationAwardKey>().Value));
            Reputations
                .ListUnreversedByAwardKeysAsync(Author, Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
                .Returns(call => Profile.Events
                    .Where(item => item.AwardKey is { } awarded
                                   && call.ArgAt<IReadOnlyCollection<string>>(1).Contains(awarded)
                                   && !item.IsReversal)
                    .ToList());

            var trust = Substitute.For<ITrustProfileRepository>();
            trust.GetByUserAsync(Author, Arg.Any<CancellationToken>()).Returns(TrustProfile.Open(Author, Now.AddDays(-30)));

            Events = Substitute.For<IIntegrationEventPublisher>();
            Rules = new ReputationRuleCatalog([]);

            Service = new ReputationService(Reputations, trust, Rules, Events, Members(erased), Clock());
        }

        public ReputationRuleCatalog Rules { get; }

        public ReputationProfile Profile { get; }

        public IReputationProfileRepository Reputations { get; }

        public IIntegrationEventPublisher Events { get; }

        public ReputationService Service { get; }
    }
}
