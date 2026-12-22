using Diaspora.Modules.Guides.Application.Mapping;
using Diaspora.Modules.Guides.Contracts.V1.Responses;
using Diaspora.Modules.Guides.Domain.Enums;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Guides;

/// <summary>
/// How a check on a guide stands is told to its author and to staff — 22 Dec 2026. Asked of every state there
/// is, so one added later is not told to readers by default.
/// </summary>
public sealed class GuideVerificationDisclosureTests
{
    private const string Badge = "expert-reviewed";
    private const string Sentence = "The office this guide sends people to does not exist.";

    private static readonly DateTimeOffset Decided = GuideLifecycleTests.Now.AddDays(1);

    public static TheoryData<GuideVerificationState> States => [.. Enum.GetValues<GuideVerificationState>()];

    [Theory]
    [MemberData(nameof(States))]
    public void Any_other_reader_is_told_only_what_is_proven(GuideVerificationState state) =>
        Told(state, forAuthor: false).Should().Be(state == GuideVerificationState.Verified
            ? new GuideTrustMarkResponse { State = "Verified", Badge = Badge, VerifiedAt = Decided }
            : new GuideTrustMarkResponse { State = "None" });

    [Theory]
    [MemberData(nameof(States))]
    public void The_author_and_staff_are_told_how_it_stands(GuideVerificationState state)
    {
        var told = Told(state, forAuthor: true);

        told.State.Should().Be(state.ToString());

        // A refusal is kept as None, and a check that lapsed as Revoked. Each keeps its reason.
        told.Reason.Should().Be(
            state is GuideVerificationState.None or GuideVerificationState.Revoked ? Sentence : null);
    }

    private static GuideTrustMarkResponse Told(GuideVerificationState state, bool forAuthor)
    {
        var guide = GuideLifecycleTests.Published();

        guide.ApplyVerificationDecision(state, Guid.NewGuid(), Badge, Sentence, Decided)
            .IsSuccess.Should().BeTrue();

        return GuideMapper.ToResponse(guide, forAuthor: forAuthor).TrustMark;
    }
}
