using Diaspora.Modules.CommunityProgramme.Application.Mapping;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Memberships;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>Whom a membership programme tells that it takes no applications for now (2 Jan 2027).</summary>
public sealed class ProgrammeRestsTests
{
    private const string Why =
        "This organization is not active at the moment, so nobody can apply for its membership.";

    /// <summary>Only somebody who holds none. Everybody else has applied already.</summary>
    [Fact]
    public void It_tells_whoever_holds_no_membership()
    {
        var told = Enum.GetValues<ProgrammeMembershipStatus>()
            .Where(status => Reason("Suspended", status) is not null);

        told.Should().BeEquivalentTo(
        [
            ProgrammeMembershipStatus.NotAMember,
            ProgrammeMembershipStatus.Eligible,
            ProgrammeMembershipStatus.Ineligible
        ]);
    }

    [Theory]
    [InlineData("Suspended", true, Why)]
    [InlineData("Archived", true, Why)]
    [InlineData("Draft", true, null)]
    [InlineData(null, true, null)]
    [InlineData("Suspended", false, null)]
    public void It_says_why_while_it_would_be_open_otherwise(string? state, bool isOpen, string? why) =>
        Reason(state, ProgrammeMembershipStatus.Eligible, isOpen).Should().Be(why);

    private static string? Reason(string? state, ProgrammeMembershipStatus status, bool isOpen = true) =>
        CommunityProgrammeMapper.ToResponse(
            MembershipProgramme.Open(
                MembershipProgrammeId.New(),
                Guid.NewGuid(),
                "A programme.",
                ProgrammeVisibility.Public,
                isOpen,
                requiresApproval: false,
                new DateTimeOffset(2027, 1, 2, 9, 0, 0, TimeSpan.Zero)).Value,
            Organizations.Called(state)!,
            _ => true,
            status,
            myMembershipId: null).CannotApplyReason;
}
