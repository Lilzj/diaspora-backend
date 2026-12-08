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
    /// <summary>Three tries, then 1, 5 and 15 minutes, then an hour each time; forgotten after a day.</summary>
    private static readonly LockoutPolicy Policy = LockoutPolicy.Create(
        3,
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)],
        TimeSpan.FromHours(24));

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

    /// <summary>
    /// <b>The tries left count down to the pause, as on a phone</b> (8 Dec 2026): that number is what
    /// the sign-in screen shows after each wrong password.
    /// </summary>
    [Fact]
    public void The_tries_left_count_down_to_the_first_pause()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var now = IdentityTestData.Now;

        var left = new List<int> { user.Security.AttemptsRemaining(now, Policy) };

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(now, Policy);
            left.Add(user.Security.AttemptsRemaining(now, Policy));
        }

        left.Should().Equal(3, 2, 1, 0);
        user.Security.IsLockedOut(now).Should().BeTrue();
        user.Security.LockoutEndsAt.Should().Be(now.AddMinutes(1), "the first pause is the policy's first");
        user.Security.PauseRemaining(now).Should().Be(TimeSpan.FromMinutes(1));
    }

    /// <summary>
    /// <b>Each wrong password after a pause ends pauses it again, for longer</b> (8 Dec 2026), and the
    /// last pause repeats. It used to be one flat pause after every run of five, so somebody guessing
    /// got five tries every quarter of an hour, all day.
    /// </summary>
    [Fact]
    public void Each_pause_after_the_first_is_longer_and_the_last_repeats()
    {
        var user = IdentityTestData.LimitedAccessUser();
        var now = IdentityTestData.Now;

        for (var i = 0; i < 3; i++)
        {
            user.RecordFailedLogin(now, Policy);
        }

        var pauses = new List<TimeSpan> { user.Security.LockoutEndsAt!.Value - now };

        for (var i = 0; i < 4; i++)
        {
            now = user.Security.LockoutEndsAt!.Value;

            user.Security.AttemptsRemaining(now, Policy).Should().Be(0,
                "once a pause is over, the next wrong password pauses again");

            user.RecordFailedLogin(now, Policy);
            pauses.Add(user.Security.LockoutEndsAt!.Value - now);
        }

        pauses.Should().Equal(
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15),
            TimeSpan.FromHours(1), TimeSpan.FromHours(1));
        user.Security.FailedLoginAttempts.Should().Be(7, "the count carries on through every pause");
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

        var afterPause = IdentityTestData.Now.AddMinutes(1);

        user.Security.IsLockedOut(afterPause).Should().BeFalse();
        user.Security.PauseRemaining(afterPause).Should().Be(TimeSpan.Zero);
        user.EnsureCanAuthenticate().IsSuccess.Should().BeTrue();
    }

    /// <summary>
    /// <b>Nothing tried during a pause changes it.</b> Each wrong password used to restart the
    /// fifteen minutes, so a member trying to remember their password kept pushing the end back.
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

        user.RecordFailedLogin(IdentityTestData.Now.AddSeconds(30), Policy);

        user.Security.Should().Be(before);
        user.Security.LockoutEndsAt.Should().Be(IdentityTestData.Now.AddMinutes(1), "the pause is not extended");
        user.DomainEvents.Should().BeEmpty("nothing changed, so nothing is announced");
    }

    /// <summary>
    /// <b>A run of wrong passwords is forgotten after a day without one.</b> Two slips a month ago do
    /// not count towards today, and neither does a run of pauses that ended yesterday.
    /// </summary>
    [Fact]
    public void A_quiet_run_of_wrong_passwords_is_forgotten()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now, Policy);

        var monthLater = IdentityTestData.Now.AddDays(30);
        user.Security.AttemptsRemaining(monthLater, Policy).Should().Be(3);

        user.RecordFailedLogin(monthLater, Policy);

        user.Security.FailedLoginAttempts.Should().Be(1);
        user.Security.IsLockedOut(monthLater).Should().BeFalse();
    }

    /// <summary>
    /// <b>A day is the boundary, and the run escalates right up to it.</b> One minute short of a day a
    /// wrong password still continues the run; at a day it starts a new one.
    /// </summary>
    [Fact]
    public void A_run_is_remembered_for_a_day_and_no_longer()
    {
        var remembered = IdentityTestData.LimitedAccessUser();
        var forgotten = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 3; i++)
        {
            remembered.RecordFailedLogin(IdentityTestData.Now, Policy);
            forgotten.RecordFailedLogin(IdentityTestData.Now, Policy);
        }

        var justUnderADay = IdentityTestData.Now.AddHours(24).AddMinutes(-1);
        var aDay = IdentityTestData.Now.AddHours(24);

        remembered.RecordFailedLogin(justUnderADay, Policy);
        forgotten.RecordFailedLogin(aDay, Policy);

        remembered.Security.LockoutEndsAt.Should().Be(justUnderADay.AddMinutes(5), "the run continued into its second pause");
        forgotten.Security.IsLockedOut(aDay).Should().BeFalse("a day without a wrong password forgets the run");
        forgotten.Security.AttemptsRemaining(aDay, Policy).Should().Be(2);
    }

    /// <summary>
    /// <b>A run that is still going is not forgotten:</b> wrong passwords minutes apart keep counting,
    /// or a guesser could pace themselves under the budget forever.
    /// </summary>
    [Fact]
    public void Wrong_passwords_minutes_apart_still_count_towards_a_lockout()
    {
        var user = IdentityTestData.LimitedAccessUser();

        user.RecordFailedLogin(IdentityTestData.Now, Policy);
        user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(14), Policy);
        user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(28), Policy);

        user.Security.IsLockedOut(IdentityTestData.Now.AddMinutes(28)).Should().BeTrue();
        user.Security.LockoutEndsAt.Should().Be(IdentityTestData.Now.AddMinutes(29));
    }

    /// <summary>
    /// <b>A password reset forgets the run and ends a pause</b>, so a member who cannot wait has a way
    /// back in that needs nobody's help, and starts with every try again.
    /// </summary>
    [Fact]
    public void A_password_reset_forgets_the_run_and_ends_a_pause()
    {
        var user = IdentityTestData.LimitedAccessUser();

        for (var i = 0; i < 4; i++)
        {
            user.RecordFailedLogin(IdentityTestData.Now.AddMinutes(i), Policy);
        }

        var reset = user.Security.WithPasswordChanged(IdentityTestData.Now.AddMinutes(4));

        reset.IsLockedOut(IdentityTestData.Now.AddMinutes(4)).Should().BeFalse();
        reset.AttemptsRemaining(IdentityTestData.Now.AddMinutes(4), Policy).Should().Be(3);
    }

    /// <summary>
    /// <b>The wrong password that starts a pause says so, once per pause.</b> That is what lets the
    /// member be told when it happens rather than on every guess.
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

        failures.Should().HaveCount(3, "the two tried during the pause record nothing");
        failures.Where(failure => failure.LockedOut).Should().ContainSingle()
            .Which.Should().BeEquivalentTo(new
            {
                FailedAttempts = 3,
                LockoutEndsAt = (DateTimeOffset?)IdentityTestData.Now.AddMinutes(1)
            });
        failures.Where(failure => !failure.LockedOut)
            .Should().OnlyContain(failure => failure.LockoutEndsAt == null);
    }

    /// <summary>
    /// <b>A wrong password says how many tries are left, and nothing else new.</b> The code and the
    /// words are the old refusal's, so a build of the app that predates the count still reads; the
    /// count travels as a detail the new app shows as "You have 2 attempts left."
    /// </summary>
    [Fact]
    public void A_wrong_password_answers_with_the_tries_left()
    {
        var refusal = UserErrors.WrongSignInDetails(2);

        refusal.Code.Should().Be(UserErrors.InvalidCredentials.Code);
        refusal.Type.Should().Be(ErrorType.Unauthorized);
        refusal.Description.Should().Be("Those sign-in details are not right.");
        refusal.Details.Should().Equal(new Dictionary<string, object> { [UserErrors.AttemptsRemainingDetail] = 2 });
    }

    /// <summary>
    /// <b>A pause answers 429 with the wait</b>, in whole minutes for the words and in seconds for the
    /// countdown. Under a minute left still reads "1 minute", never "0 minutes".
    /// </summary>
    [Theory]
    [InlineData(300, "Too many attempts. Try again in 5 minutes.", 300)]
    [InlineData(61, "Too many attempts. Try again in 2 minutes.", 61)]
    [InlineData(30, "Too many attempts. Try again in 1 minute.", 30)]
    [InlineData(0.2, "Too many attempts. Try again in 1 minute.", 1)]
    public void A_pause_answers_with_the_wait(double seconds, string description, int retryAfter)
    {
        var refusal = UserErrors.SignInPaused(TimeSpan.FromSeconds(seconds));

        refusal.Code.Should().Be("Identity.User.SignInPaused");
        refusal.Type.Should().Be(ErrorType.RateLimited);
        refusal.Description.Should().Be(description);
        refusal.Details.Should().Equal(new Dictionary<string, object> { [Error.RetryAfterDetail] = retryAfter });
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
        user.Security.AttemptsRemaining(IdentityTestData.Now, Policy).Should().Be(3);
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
