using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Integration;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.Modules.CommunityProgramme.Domain.Enums;
using Diaspora.Modules.CommunityProgramme.Domain.Identifiers;
using Diaspora.Modules.CommunityProgramme.Domain.Polls;
using Diaspora.Modules.CommunityProgramme.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>
/// An organization's poll takes no votes while the organization is away (owner, 2 Jan 2027), and says so without saying
/// what became of it.
/// </summary>
public sealed class PollsRestTests
{
    private const string Away = "This organization is not active at the moment, so nobody can vote in its polls.";

    private static readonly DateTimeOffset Now = new(2027, 1, 2, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Suspended", Away)]
    [InlineData("Archived", Away)]
    [InlineData("Deleted", Away)]
    [InlineData("Draft", null)]
    [InlineData("Submitted", null)]
    [InlineData(null, null)]
    public async Task It_goes_by_what_the_organization_is(string? state, string? reason) =>
        (await ReasonAsync(Poll(), state)).Should().Be(reason);

    /// <summary>A neighbourhood's question belongs to nobody who could be away.</summary>
    [Fact]
    public async Task A_poll_of_no_organization_goes_on() =>
        (await ReasonAsync(Poll(ofOrganization: false), "Deleted")).Should().BeNull();

    [Fact]
    public async Task What_the_poll_itself_says_comes_first()
    {
        (await ReasonAsync(Poll(), "Suspended", hasVoted: true)).Should().Be("You have already voted.");
        (await ReasonAsync(Poll(allowsChange: true), "Suspended", hasVoted: true)).Should().Be(Away);

        var closed = Poll();
        closed.MoveTo(PollStatus.Closed, Now).IsSuccess.Should().BeTrue();
        (await ReasonAsync(closed, "Suspended")).Should().Be("This poll has closed.");
    }

    private static Task<string?> ReasonAsync(CommunityPoll poll, string? state, bool hasVoted = false) =>
        new PollAudienceResolver(
                new CommunityProgrammeAccessService(
                    Substitute.For<ICurrentUser>(), Substitute.For<IOrganizationDirectory>()),
                Substitute.For<IOptionsMonitor<CommunityProgrammeOptions>>())
            .CannotVoteReasonAsync(poll, Organizations.Called(state), UserId.New(), hasVoted);

    private static CommunityPoll Poll(bool ofOrganization = true, bool allowsChange = false)
    {
        var poll = CommunityPoll.Draft(
            CommunityPollId.New(),
            UserId.New(),
            "Should we move the meeting?",
            PollVotingType.OpenResponse,
            PollAudience.Public,
            Now).Value;

        poll.Describe(
            null,
            ofOrganization ? Guid.NewGuid() : null,
            neighborhoodAreaId: null,
            countryCode: null,
            maxSelections: null,
            isAnonymous: false,
            allowsChange,
            showResultsBeforeClose: true,
            opensAt: null,
            closesAt: null,
            Now).IsSuccess.Should().BeTrue();
        poll.Publish(Now).IsSuccess.Should().BeTrue();

        return poll;
    }
}
