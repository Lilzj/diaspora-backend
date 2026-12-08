using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.SharedKernel;

/// <summary>
/// The values an error carries beside its description (8 Dec 2026): what a caller acts on, such as
/// how long to wait, rather than what it reads.
/// </summary>
public class ErrorDetailsTests
{
    private static readonly Error Refusal = Error.Unauthorized("Test.Refused", "Refused.");

    [Fact]
    public void An_error_carries_no_details_unless_given_some()
    {
        Refusal.Details.Should().BeEmpty();
        Error.None.Details.Should().BeEmpty();
    }

    [Fact]
    public void A_detail_is_added_to_a_copy_and_the_original_is_untouched()
    {
        var counted = Refusal.WithDetail("attemptsRemaining", 2);

        counted.Details.Should().Equal(new Dictionary<string, object> { ["attemptsRemaining"] = 2 });
        counted.Code.Should().Be(Refusal.Code);
        Refusal.Details.Should().BeEmpty("a static error is shared, so it must never change");
    }

    [Fact]
    public void A_detail_given_twice_keeps_the_last_value()
    {
        Refusal.WithDetail("attemptsRemaining", 2).WithDetail("attemptsRemaining", 1)
            .Details.Should().Equal(new Dictionary<string, object> { ["attemptsRemaining"] = 1 });
    }

    /// <summary>
    /// Compared by content: the compiler's equality would compare the dictionaries by reference, and
    /// two refusals with the same numbers would be unequal.
    /// </summary>
    [Fact]
    public void Two_errors_with_the_same_details_are_equal_and_with_different_ones_are_not()
    {
        Refusal.WithDetail("attemptsRemaining", 2).Should().Be(Refusal.WithDetail("attemptsRemaining", 2));
        Refusal.WithDetail("attemptsRemaining", 2).GetHashCode()
            .Should().Be(Refusal.WithDetail("attemptsRemaining", 2).GetHashCode());

        Refusal.WithDetail("attemptsRemaining", 2).Should().NotBe(Refusal.WithDetail("attemptsRemaining", 1));
        Refusal.WithDetail("attemptsRemaining", 2).Should().NotBe(Refusal);
        (Refusal == Error.Unauthorized("Test.Refused", "Refused.")).Should().BeTrue();
    }

    [Theory]
    [InlineData(300, 300)]
    [InlineData(0.4, 1)]
    [InlineData(59.01, 60)]
    [InlineData(0, 1)]
    public void A_wait_is_whole_seconds_rounded_up_and_never_zero(double seconds, int expected)
    {
        var paused = Refusal.WithRetryAfter(TimeSpan.FromSeconds(seconds));

        paused.Details[Error.RetryAfterDetail].Should().Be(expected);
        paused.RetryAfterHeaderValue().Should().Be(expected.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void An_error_without_a_wait_has_no_header_value()
    {
        Refusal.RetryAfterHeaderValue().Should().BeNull();
        Refusal.WithDetail("attemptsRemaining", 2).RetryAfterHeaderValue().Should().BeNull();
    }
}
