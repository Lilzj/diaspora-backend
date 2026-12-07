using Diaspora.Domain.Identity.AccessStates;
using Diaspora.Domain.Identity.Errors;
using Diaspora.Domain.Identity.Events;
using Diaspora.Domain.Identity.Policies;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Domain;

public class UserAuthenticationTests
{
    private static readonly LockoutPolicy Policy = LockoutPolicy.Create(3, TimeSpan.FromMinutes(15));

    [Fact]
    public void A_verified_member_may_authenticate()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Failed_sign_ins_accumulate()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now, Policy);

        user.Security.FailedLoginAttempts.Should().Be(2);
        user.Security.IsLockedOut(IdentityTestData.Now).Should().BeFalse();
    }

    [Fact]
    public void The_attempt_budget_triggers_a_temporary_lockout()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        user.Security.IsLockedOut(IdentityTestData.Now).Should().BeTrue();
        user.Security.LockoutEndsAt.Should().Be(IdentityTestData.Now.AddMinutes(15));
    }

    /// <summary>
    /// <b>A lockout pauses new sign-ins and nothing else</b> (7 Dec 2026). <c>EnsureCanAuthenticate</c>
    /// is asked on every request a token makes and on every refresh, and while it counted the lockout
    /// five wrong passwords from a stranger failed every token the member held and the next refresh
    /// revoked their session.
    /// </summary>
    [Fact]
    public void A_lockout_leaves_an_open_session_alone()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        user.Security.IsLockedOut(IdentityTestData.Now).Should().BeTrue();
        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue(
            "a session that is already open is not a sign-in, and a lockout pauses sign-ins only");
    }

    [Fact]
    public void A_temporary_lockout_does_not_move_the_member_off_the_access_ladder()
    {
        // The distinction that keeps a forgotten password from looking like a security
        // incident: the counter locks, the access state does not change.
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 5; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        user.AccessState.Should().Be(AccessState.LimitedAccess);
        user.AccountStatus.Should().Be(AccountStatus.Active);
    }

    [Fact]
    public void A_temporary_lockout_heals_on_its_own()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        var afterLockout = IdentityTestData.Now.AddMinutes(16);

        user.Security.IsLockedOut(afterLockout).Should().BeFalse();
        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// <b>Nothing tried during a lockout changes it.</b> Each wrong password used to restart the
    /// fifteen minutes, so a member trying to remember their password kept pushing the end back, and
    /// anybody who knew their address could hold it shut with one guess a quarter of an hour.
    /// </summary>
    [Fact]
    public void A_wrong_password_during_a_lockout_changes_nothing()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        user.ClearDomainEvents();
        var before = user.Security;

        user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(10), Policy);

        user.Security.Should().Be(before);
        user.Security.LockoutEndsAt.Should().Be(IdentityTestData.Now.AddMinutes(15), "the lockout is not extended");
        user.DomainEvents.Should().BeEmpty("nothing changed, so nothing is announced");
    }

    /// <summary>
    /// <b>After a lockout the count starts again.</b> It used to carry on from where it stopped, so a
    /// single slip after a lockout started another one.
    /// </summary>
    [Fact]
    public void After_a_lockout_ends_the_count_starts_again()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        var afterLockout = IdentityTestData.Now.AddMinutes(16);
        user.RecordFailedLogin(afterLockout, Policy);

        user.Security.FailedLoginAttempts.Should().Be(1);
        user.Security.IsLockedOut(afterLockout).Should().BeFalse("one slip after a lockout is one slip");
    }

    /// <summary>
    /// <b>A run of wrong passwords is forgotten once it has been quiet for as long as a lockout
    /// lasts.</b> Two slips a month ago no longer count towards today.
    /// </summary>
    [Fact]
    public void A_quiet_run_of_wrong_passwords_is_forgotten()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now, Policy);

        var monthLater = IdentityTestData.Now.AddDays(30);
        user.RecordFailedLogin(monthLater, Policy);

        user.Security.FailedLoginAttempts.Should().Be(1);
        user.Security.IsLockedOut(monthLater).Should().BeFalse();
    }

    /// <summary>
    /// <b>A run that is still going is not forgotten:</b> wrong passwords a few minutes apart keep
    /// counting, or a guesser could pace themselves under the budget forever.
    /// </summary>
    [Fact]
    public void Wrong_passwords_minutes_apart_still_count_towards_a_lockout()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(14), Policy);
        user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(28), Policy);

        user.Security.IsLockedOut(IdentityTestData.Now.AddMinutes(28)).Should().BeTrue();
        user.Security.LockoutEndsAt.Should().Be(IdentityTestData.Now.AddMinutes(43));
    }

    /// <summary>
    /// <b>The wrong password that starts a lockout says so, once.</b> That is what lets the member be
    /// told when it happens rather than on every guess.
    /// </summary>
    [Fact]
    public void Only_the_wrong_password_that_starts_a_lockout_announces_it()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 5; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        var failures = user.DomainEvents.OfType<UserLoginFailedDomainEvent>().ToList();

        failures.Should().HaveCount(3, "the two tried during the lockout record nothing");
        failures.Where(failure => failure.LockedOut).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                FailedAttempts = 3,
                LockoutEndsAt = (DateTimeOffset?)IdentityTestData.Now.AddMinutes(15)
            });
        failures.Where(failure => !failure.LockedOut)
            .Should().OnlyContain(failure => failure.LockoutEndsAt == null);
    }

    /// <summary>
    /// <b>One refusal for an unknown address, a wrong password and a lockout, worded from the
    /// policy.</b> It cannot say which it was, so it states the rule: a member whose right password is
    /// refused during a lockout has no other way to learn why.
    /// </summary>
    [Fact]
    public void The_sign_in_refusal_states_the_lockout_rule_and_keeps_its_code()
    {
        var refusal = UserErrors.SignInRefused(LockoutPolicy.Create(5, TimeSpan.FromMinutes(15)));

        refusal.Code.Should().Be(UserErrors.InvalidCredentials.Code);
        refusal.Type.Should().Be(ErrorType.Unauthorized);
        refusal.Description.Should().Be(
            "Those sign-in details are not right. After 5 wrong passwords in a row, signing in pauses for 15 minutes.");
    }

    [Fact]
    public void The_sign_in_refusal_counts_in_the_singular_too()
    {
        var refusal = UserErrors.SignInRefused(LockoutPolicy.Create(1, TimeSpan.FromMinutes(1)));

        refusal.Description.Should().Be(
            "Those sign-in details are not right. After 1 wrong password, signing in pauses for 1 minute.");
    }

    [Fact]
    public void A_successful_sign_in_clears_the_failure_counters()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now, Policy);

        user.RecordSuccessfulLogin(SessionId.New(), IdentityTestData.Now);

        user.Security.FailedLoginAttempts.Should().Be(0);
        user.Security.LockoutEndsAt.Should().BeNull();
        user.LastLoginAt.Should().Be(IdentityTestData.Now);
    }

    [Fact]
    public void A_successful_sign_in_raises_the_logged_in_event()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordSuccessfulLogin(SessionId.New(), IdentityTestData.Now);

        user.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<UserLoggedInDomainEvent>();
    }

    [Fact]
    public void A_locked_account_cannot_authenticate()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.Lock("Suspected compromise", IdentityTestData.Now);

        var result = user.EnsureCanAuthenticate();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Identity.User.AccountLocked");
    }

    [Fact]
    public void A_disabled_account_cannot_authenticate()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.Disable("Closed on request", IdentityTestData.Now);

        var result = user.EnsureCanAuthenticate();

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Identity.User.AccountDisabled");
    }

    [Fact]
    public void A_suspended_account_can_still_reach_the_suspension_screen()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.Suspend("Under review", null, IdentityTestData.Now);

        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void A_soft_deleted_account_cannot_authenticate()
    {
        var user = IdentityTestData.LimitedAccessUser();
        user.MarkDeleted(IdentityTestData.Now, "admin");

        user.EnsureCanAuthenticate().IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Soft_deletion_rotates_the_security_stamp_so_live_tokens_stop_working()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var before = user.Security.SecurityStamp;

        user.MarkDeleted(IdentityTestData.Now, "admin");

        user.Security.SecurityStamp.Should().BeGreaterThan(before);
    }
}
