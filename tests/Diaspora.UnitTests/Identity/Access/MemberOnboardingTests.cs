using Diaspora.Application.Identity.Access;
using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Trust;
using Diaspora.Domain.Identity.Users;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Identity.Access;

/// <summary>
/// Who has finished joining, as Identity answers it for everybody else — 23 Dec 2026. Recommendations had been
/// telling it from the name of an account's state, and waited for a name that no state has.
/// </summary>
public sealed class MemberOnboardingTests
{
    private const string Why = "Asked three buyers to pay outside the platform.";

    /// <summary>The way up, a step at a time, and whether somebody who stands there has joined.</summary>
    private static readonly (AccessState Rung, Action<User> Step, bool HasJoined)[] Ladder =
    [
        (AccessState.RegistrationStarted, _ => { }, false),
        (AccessState.PhoneVerificationPending, user => user.BeginPhoneVerification(IdentityTestData.Now), false),
        (AccessState.LimitedAccess, user => user.ConfirmPhoneVerified(IdentityTestData.Now), true),
        (AccessState.VerificationPending, user => user.RequestVerification(IdentityTestData.Now), true),
        (AccessState.VerificationUnderReview, user => Decide(user, TrustDecisionOutcome.UnderReview), true),
        (AccessState.Verified, user => Decide(user, TrustDecisionOutcome.Granted), true)
    ];

    [Fact]
    public async Task Somebody_has_joined_once_their_phone_number_is_confirmed()
    {
        Ladder.Select(step => step.Rung).Should().BeEquivalentTo(
            AccessState.All.Where(state => !state.IsRestricted), "a new state needs an answer here as well");

        foreach (var (rung, _, hasJoined) in Ladder)
        {
            (await HasCompletedAsync(StandingOn(rung))).Should().Be(hasJoined, rung.Name);
        }
    }

    /// <summary>
    /// Also when an account is stopped twice: the second restriction does not hide what came before the first.
    /// </summary>
    [Fact]
    public async Task Stopping_an_account_does_not_change_whether_somebody_has_joined()
    {
        Action<User>[] stops =
        [
            user => user.Suspend(Why, null, IdentityTestData.Now),
            user => user.Lock(Why, IdentityTestData.Now),
            user => user.Disable(Why, IdentityTestData.Now),
            user =>
            {
                user.Suspend(Why, null, IdentityTestData.Now);
                user.Lock(Why, IdentityTestData.Now);
            }
        ];

        var stoppedAt = new HashSet<AccessState>();

        foreach (var (rung, _, hasJoined) in Ladder)
        {
            foreach (var stop in stops)
            {
                var user = StandingOn(rung);
                stop(user);
                stoppedAt.Add(user.AccessState);

                (await HasCompletedAsync(user)).Should().Be(hasJoined, $"{rung.Name}, then {user.AccessState.Name}");
            }
        }

        stoppedAt.Should().Contain(
            AccessState.All.Where(state => state.IsRestricted), "a new restriction needs an answer here as well");
    }

    [Fact]
    public async Task Somebody_without_an_account_has_not_joined()
    {
        (await new MemberOnboarding(Accounts()).HasCompletedAsync(Guid.NewGuid())).Should().BeFalse();
    }

    [Fact]
    public async Task An_account_is_read_once_however_often_it_is_asked_about()
    {
        var user = StandingOn(AccessState.LimitedAccess);
        var accounts = Accounts(user);
        var onboarding = new MemberOnboarding(accounts);

        for (var row = 0; row < 10; row++)
        {
            (await onboarding.HasCompletedAsync(user.Id.Value)).Should().BeTrue();
        }

        await accounts.Received(1).GetByIdsAsync(Arg.Any<IReadOnlyCollection<UserId>>(), Arg.Any<CancellationToken>());
    }

    private static Task<bool> HasCompletedAsync(User user) =>
        new MemberOnboarding(Accounts(user)).HasCompletedAsync(user.Id.Value);

    private static User StandingOn(AccessState rung)
    {
        var user = IdentityTestData.RegisterUser();

        foreach (var (reached, step, _) in Ladder)
        {
            step(user);

            if (reached == rung)
            {
                break;
            }
        }

        user.AccessState.Should().Be(rung);

        return user;
    }

    private static void Decide(User user, TrustDecisionOutcome outcome) =>
        user.ApplyTrustDecision(TrustDecision.Create(outcome, IdentityTestData.Now), IdentityTestData.Now);

    private static IUserRepository Accounts(params User[] users)
    {
        var repository = Substitute.For<IUserRepository>();

        repository.GetByIdsAsync(Arg.Any<IReadOnlyCollection<UserId>>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var ids = call.Arg<IReadOnlyCollection<UserId>>();

                return [.. users.Where(user => ids.Contains(user.Id))];
            });

        return repository;
    }
}
