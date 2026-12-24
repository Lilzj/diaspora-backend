using Diaspora.Contracts.Moderation.V1;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Operations;

/// <summary>
/// What an erasure leaves alone because a moderator hid it (23 Dec 2026): everything the first time, as the member was
/// told, and afterwards only what staff still have to decide about.
/// </summary>
public sealed class ErasureReviewsTests
{
    private static readonly Guid Member = Guid.NewGuid();
    private static readonly Guid Decided = Guid.NewGuid();
    private static readonly Guid Undecided = Guid.NewGuid();
    private static readonly Guid[] Hidden = [Decided, Undecided];

    private readonly ErasureContext _erasure = new();
    private readonly IModerationReviews _staff = Substitute.For<IModerationReviews>();

    public ErasureReviewsTests() =>
        _staff.StillOpenAsync(ModerationContentTypes.Guide, default!, default)
            .ReturnsForAnyArgs(new HashSet<Guid> { Undecided });

    [Fact]
    public async Task The_first_time_everything_hidden_waits_and_nobody_is_asked()
    {
        _erasure.Begin(Member);

        (await WaitingAsync(_staff)).Should().BeEquivalentTo(Hidden);

        _staff.ReceivedCalls().Should().BeEmpty();
    }

    [Fact]
    public async Task Afterwards_only_what_staff_still_have_to_decide_about_waits()
    {
        _erasure.BeginAgain(Member, complaintsPeriodOver: false);

        (await WaitingAsync(_staff)).Should().BeEquivalentTo([Undecided]);
    }

    /// <summary>Not knowing is no reason to delete.</summary>
    [Fact]
    public async Task Without_anybody_to_ask_everything_goes_on_waiting()
    {
        _erasure.BeginAgain(Member, complaintsPeriodOver: true);

        (await WaitingAsync(staff: null)).Should().BeEquivalentTo(Hidden);
    }

    private Task<IReadOnlySet<Guid>> WaitingAsync(IModerationReviews? staff) =>
        new ErasureReviews(_erasure, staff).StillWaitingAsync(Member, ModerationContentTypes.Guide, Hidden);
}
