using System.ComponentModel.DataAnnotations;
using Diaspora.Infrastructure.Identity.Options;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Security;

/// <summary>
/// The pause schedule as configured (8 Dec 2026). The options are validated on start, so every
/// refusal here is a deployment that will not boot rather than a sign-in that misbehaves.
/// </summary>
public class LockoutOptionsTests
{
    [Fact]
    public void The_defaults_are_valid_and_name_the_phone_like_schedule()
    {
        var options = new LockoutOptions();

        Validate(options).Should().BeEmpty();
        options.Pauses().Should().Equal(
            TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15), TimeSpan.FromMinutes(60));
    }

    [Fact]
    public void Spaces_around_the_minutes_are_allowed()
    {
        new LockoutOptions { PauseMinutes = " 2 , 10,30 " }.Pauses()
            .Should().Equal(TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30));
    }

    [Theory]
    [InlineData("")]
    [InlineData("soon")]
    [InlineData("1,5,x")]
    [InlineData("0,5")]
    [InlineData("1.5,5")]
    [InlineData("-1,5")]
    [InlineData("1,5,1441")]
    public void A_schedule_that_is_not_whole_minutes_from_one_to_a_day_is_refused(string pauseMinutes)
    {
        Validate(new LockoutOptions { PauseMinutes = pauseMinutes })
            .Should().ContainSingle().Which.MemberNames.Should().Contain(nameof(LockoutOptions.PauseMinutes));
    }

    [Fact]
    public void A_pause_shorter_than_the_one_before_is_refused()
    {
        Validate(new LockoutOptions { PauseMinutes = "15,5" })
            .Should().ContainSingle().Which.ErrorMessage.Should().Contain("at least as long as the one before");
    }

    [Fact]
    public void Remembering_a_run_for_no_longer_than_the_longest_pause_is_refused()
    {
        Validate(new LockoutOptions { PauseMinutes = "1,5,15,1440", ForgetFailuresAfterHours = 24 })
            .Should().ContainSingle().Which.MemberNames.Should().Contain(nameof(LockoutOptions.ForgetFailuresAfterHours));
    }

    private static List<ValidationResult> Validate(LockoutOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
