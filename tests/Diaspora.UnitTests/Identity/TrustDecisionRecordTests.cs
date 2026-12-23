using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Commands.Verification.ApplyTrustDecision;
using Diaspora.Application.Identity.Models;
using Diaspora.Contracts.Identity.V1.Responses;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Identity;

/// <summary>
/// What the account's security history says about a decision from Trust. Staff read it, and so does the member.
/// It is the only record of a decision about an account that is suspended or locked, because the account itself
/// has not moved.
/// </summary>
public sealed class TrustDecisionRecordTests
{
    private readonly IUserRepository _users = Substitute.For<IUserRepository>();
    private readonly ISecurityEventWriter _history = Substitute.For<ISecurityEventWriter>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();
    private readonly List<string?> _recorded = [];

    public TrustDecisionRecordTests() =>
        _history.WriteAsync(Arg.Do<SecurityEventDraft>(entry => _recorded.Add(entry.Description)), Arg.Any<CancellationToken>());

    [Fact]
    public async Task A_decision_that_moves_the_member_says_where_they_are_now()
    {
        var result = await DecideAsync(IdentityTestData.LimitedAccessUser(), "Granted");

        result.Value.State.Should().Be("Verified");
        _recorded.Should().Equal("Trust decision 'Granted' applied; access state is now Verified.");
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_decision_about_a_suspended_member_says_what_waits_for_them()
    {
        var member = IdentityTestData.LimitedAccessUser();
        member.Suspend("Asked three buyers to pay outside the platform.", null, IdentityTestData.Now);

        var result = await DecideAsync(member, "Granted");

        result.Value.State.Should().Be("Suspended");
        _recorded.Should().Equal(
            "Trust decision 'Granted' applied; the account stays Suspended and returns to Verified once that is lifted.");
        await _unitOfWork.Received(1).SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    /// <summary>An approval sent again, and a check that was refused while another one still verifies them.</summary>
    [Theory]
    [InlineData("Granted")]
    [InlineData("Unchanged")]
    public async Task A_decision_that_changes_nothing_is_not_recorded(string outcome)
    {
        var result = await DecideAsync(IdentityTestData.VerifiedUser(), outcome);

        result.Value.State.Should().Be("Verified");
        _recorded.Should().BeEmpty();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_decision_about_a_closed_account_is_refused_and_not_recorded()
    {
        var member = IdentityTestData.VerifiedUser();
        member.Disable("Posing as somebody else.", IdentityTestData.Now);

        var result = await DecideAsync(member, "Granted");

        result.Error.Should().Be(UserErrors.AccountDisabled);
        _recorded.Should().BeEmpty();
        await _unitOfWork.DidNotReceive().SaveChangesAsync(Arg.Any<CancellationToken>());
    }

    private Task<Result<AccessStateResponse>> DecideAsync(User member, string outcome)
    {
        _users.GetByIdAsync(member.Id, Arg.Any<CancellationToken>()).Returns(member);

        var handler = new ApplyTrustDecisionCommandHandler(
            _users,
            PlatformCatalogFixture.AccessGateway,
            _history,
            _unitOfWork,
            new FakeClock(IdentityTestData.Now),
            NullLogger<ApplyTrustDecisionCommandHandler>.Instance);

        return handler.Handle(
            new ApplyTrustDecisionCommand { UserId = member.Id.Value, Outcome = outcome, DecidedBy = "trust-engine" },
            CancellationToken.None);
    }
}
