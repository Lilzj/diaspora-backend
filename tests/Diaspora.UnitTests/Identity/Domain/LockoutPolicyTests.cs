using Diaspora.Domain.Identity.Policies;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Domain;

/// <summary>
/// The pause schedule (8 Dec 2026): a few tries, then pauses that grow, like a phone's lock screen.
/// </summary>
public class LockoutPolicyTests
{
    private static readonly TimeSpan[] PhoneLike =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)];

    [Fact]
    public void The_default_is_five_tries_then_one_five_fifteen_minutes_then_an_hour()
    {
        var policy = LockoutPolicy.Default;

        policy.MaxFailedAttempts.Should().Be(5);
        policy.Pauses.Should().Equal(PhoneLike);
        policy.ForgetFailuresAfter.Should().Be(TimeSpan.FromHours(24));
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(6, 5)]
    [InlineData(7, 15)]
    [InlineData(8, 60)]
    [InlineData(40, 60)]
    public void Each_wrong_password_past_the_budget_takes_the_next_pause_and_the_last_repeats(
        int failedAttempts, int minutes)
    {
        LockoutPolicy.Default.PauseAfter(failedAttempts).Should().Be(TimeSpan.FromMinutes(minutes));
    }

    [Fact]
    public void A_pause_asked_for_before_the_budget_is_spent_is_the_first()
    {
        LockoutPolicy.Default.PauseAfter(1).Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void A_policy_with_no_tries_is_refused()
    {
        var create = () => LockoutPolicy.Create(0, PhoneLike, TimeSpan.FromDays(1));

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void A_policy_with_no_pauses_is_refused()
    {
        var create = () => LockoutPolicy.Create(5, [], TimeSpan.FromDays(1));

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_pause_of_no_time_is_refused()
    {
        var create = () => LockoutPolicy.Create(5, [TimeSpan.Zero], TimeSpan.FromDays(1));

        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void A_pause_shorter_than_the_one_before_is_refused()
    {
        var create = () => LockoutPolicy.Create(
            5, [TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(5)], TimeSpan.FromDays(1));

        create.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("pauses");
    }

    /// <summary>
    /// A run forgotten during its own pause would make the next pause the first again, so a policy
    /// that remembers for no longer than its longest pause never escalates past it.
    /// </summary>
    [Fact]
    public void Remembering_a_run_for_no_longer_than_the_longest_pause_is_refused()
    {
        var create = () => LockoutPolicy.Create(5, PhoneLike, TimeSpan.FromHours(1));

        create.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("forgetFailuresAfter");
    }

    [Fact]
    public void Two_policies_with_the_same_schedule_are_equal_and_a_different_pause_is_not()
    {
        var same = LockoutPolicy.Create(5, PhoneLike, TimeSpan.FromHours(24));
        var longerLast = LockoutPolicy.Create(
            5, [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(2)],
            TimeSpan.FromHours(24));

        same.Should().Be(LockoutPolicy.Default);
        longerLast.Should().NotBe(LockoutPolicy.Default);
    }

    [Fact]
    public void Changing_the_list_it_was_made_from_does_not_change_the_policy()
    {
        var pauses = new List<TimeSpan>(PhoneLike);
        var policy = LockoutPolicy.Create(5, pauses, TimeSpan.FromHours(24));

        pauses[0] = TimeSpan.FromHours(3);

        policy.Pauses[0].Should().Be(TimeSpan.FromMinutes(1));
    }
}
