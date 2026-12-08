using Diaspora.Domain.Identity.Policies;
using Diaspora.Infrastructure.Identity.Security;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Security;

/// <summary>
/// Wrong passwords typed for an address with no account (8 Dec 2026). They must count down and
/// pause exactly as an account's do, or the number of tries left would tell anyone who is registered.
/// </summary>
public class UnknownAddressSignInAttemptsTests
{
    private static readonly LockoutPolicy Policy = LockoutPolicy.Create(
        3,
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromHours(1)],
        TimeSpan.FromHours(24));

    /// <summary>
    /// <b>The property the whole class exists for:</b> the same wrong passwords at the same moments
    /// leave an unknown address in exactly the state they leave an account in — tries left, pause and
    /// its end, at every step, through the escalation and past the point a run is forgotten.
    /// </summary>
    [Fact]
    public void An_unknown_address_counts_down_and_pauses_exactly_as_an_account_does()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();
        var user = IdentityTestData.LimitedAccessUser();
        var start = IdentityTestData.Now;

        TimeSpan[] moments =
        [
            TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(20), // the third pauses for 1 minute
            TimeSpan.FromSeconds(50),                                          // during the pause: changes nothing
            TimeSpan.FromSeconds(80),                                          // after it: pauses for 5 minutes
            TimeSpan.FromMinutes(7),                                           // after that: 15 minutes
            TimeSpan.FromMinutes(23),                                          // after that: an hour
            TimeSpan.FromHours(30)                                             // a day after the last: a new run
        ];

        foreach (var moment in moments)
        {
            var now = start + moment;

            if (!user.Security.IsLockedOut(now))
            {
                user.RecordFailedLogin(now, Policy);
            }

            var unknown = attempts.Current("nobody@example.com", now);
            if (!unknown.IsLockedOut(now))
            {
                unknown = attempts.RecordFailure("nobody@example.com", now, Policy);
            }

            unknown.IsLockedOut(now).Should().Be(user.Security.IsLockedOut(now), $"at {moment}");
            unknown.AttemptsRemaining(now, Policy).Should().Be(user.Security.AttemptsRemaining(now, Policy), $"at {moment}");
            unknown.PauseRemaining(now).Should().Be(user.Security.PauseRemaining(now), $"at {moment}");
        }
    }

    [Fact]
    public void An_address_never_tried_has_every_try_left()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();

        var security = attempts.Current("nobody@example.com", IdentityTestData.Now);

        security.IsLockedOut(IdentityTestData.Now).Should().BeFalse();
        security.AttemptsRemaining(IdentityTestData.Now, Policy).Should().Be(3);
    }

    /// <summary>Sign-in normalises an address before looking it up, so the count must too.</summary>
    [Fact]
    public void The_same_address_in_another_case_or_with_spaces_shares_one_count()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();

        attempts.RecordFailure("Nobody@Example.com", IdentityTestData.Now, Policy);
        attempts.RecordFailure(" nobody@example.COM ", IdentityTestData.Now, Policy);

        attempts.Current("nobody@example.com", IdentityTestData.Now)
            .AttemptsRemaining(IdentityTestData.Now, Policy).Should().Be(1);
    }

    [Fact]
    public void Two_addresses_keep_separate_counts()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();

        attempts.RecordFailure("one@example.com", IdentityTestData.Now, Policy);
        attempts.RecordFailure("one@example.com", IdentityTestData.Now, Policy);

        attempts.Current("two@example.com", IdentityTestData.Now)
            .AttemptsRemaining(IdentityTestData.Now, Policy).Should().Be(3);
    }

    [Fact]
    public void A_run_is_forgotten_a_day_after_its_last_wrong_password()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();

        attempts.RecordFailure("nobody@example.com", IdentityTestData.Now, Policy);
        attempts.RecordFailure("nobody@example.com", IdentityTestData.Now, Policy);

        var aDayLater = IdentityTestData.Now.AddHours(24);

        attempts.Current("nobody@example.com", aDayLater).AttemptsRemaining(aDayLater, Policy).Should().Be(3);
    }

    /// <summary>
    /// <b>Full, it still counts the newest address.</b> Anybody can fill it, so making room has to
    /// drop old entries rather than refuse new ones: refusing would leave every new unknown address
    /// stuck on its first count, which is exactly the tell the class exists to remove.
    /// </summary>
    [Fact]
    public void When_full_it_makes_room_and_still_counts_the_newest_address()
    {
        var attempts = new InMemoryUnknownAddressSignInAttempts();
        var now = IdentityTestData.Now;

        for (var i = 0; i < InMemoryUnknownAddressSignInAttempts.Capacity; i++)
        {
            attempts.RecordFailure($"filler-{i}@example.com", now.AddMilliseconds(i), Policy);
        }

        var later = now.AddMinutes(1);
        attempts.RecordFailure("newest@example.com", later, Policy);
        attempts.RecordFailure("newest@example.com", later, Policy);

        attempts.Current("newest@example.com", later).AttemptsRemaining(later, Policy).Should().Be(1);
        attempts.Current("filler-0@example.com", later).AttemptsRemaining(later, Policy)
            .Should().Be(3, "the oldest entry made room for the newest");
    }
}
