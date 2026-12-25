using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Series;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.CommunityLife;

/// <summary>
/// Which day of its series a date has, and which days it takes.
/// <para>
/// Both are read from a row that holds instants. An evening in New York is the next day in UTC, so a
/// mistake here moves every date of a series by one.
/// </para>
/// </summary>
public class WrittenOccurrenceTests
{
    /// <summary>Nine in the evening on Saturday 20 February in New York, which is Sunday in UTC.</summary>
    private static readonly WrittenOccurrence Saturday = new(
        new DateTimeOffset(2027, 2, 21, 2, 0, 0, TimeSpan.Zero),
        OriginalStartsAt: null,
        "America/New_York",
        EventStatus.Published,
        CancellationReason: null,
        IsDeleted: false);

    private static readonly DateOnly TheTwentieth = new(2027, 2, 20);

    /// <summary>The day is the one on the wall where it is held.</summary>
    [Fact]
    public void The_day_is_read_in_the_dates_own_time_zone()
    {
        Saturday.Day.Should().Be(TheTwentieth);
        Saturday.TakenDays.Should().OnlyContain(day => day == TheTwentieth);
    }

    /// <summary>A date that was moved takes the day it left and the day it is on.</summary>
    [Fact]
    public void A_date_that_was_moved_takes_both_days()
    {
        var moved = Saturday with
        {
            OriginalStartsAt = Saturday.StartsAt,
            StartsAt = Saturday.StartsAt.AddDays(3)
        };

        moved.Day.Should().Be(TheTwentieth);
        moved.TakenDays.Should().Equal(TheTwentieth, TheTwentieth.AddDays(3));

        // Called off after that, it holds only the day the organiser decided about.
        (moved with { Status = EventStatus.Cancelled }).TakenDays.Should().Equal(TheTwentieth);
    }

    /// <summary>
    /// A day somebody called off or deleted stays taken, so no date comes back on it. One that a changed
    /// pattern left does not: nobody decided against that day.
    /// </summary>
    [Fact]
    public void Only_a_day_a_changed_pattern_left_is_free_again()
    {
        var calledOff = Saturday with { Status = EventStatus.Cancelled, CancellationReason = "Snow" };
        var left = calledOff with { CancellationReason = WrittenOccurrence.PatternChanged };

        calledOff.TakenDays.Should().Equal(TheTwentieth);
        (Saturday with { IsDeleted = true }).TakenDays.Should().Equal(TheTwentieth);
        left.TakenDays.Should().BeEmpty();
    }

    /// <summary>One that has begun, was called off or was deleted is not to come.</summary>
    [Fact]
    public void Only_a_date_that_is_on_and_has_not_begun_is_to_come()
    {
        var before = Saturday.StartsAt.AddHours(-1);

        Saturday.IsToCome(before).Should().BeTrue();
        Saturday.IsToCome(Saturday.StartsAt.AddMinutes(1)).Should().BeFalse();
        (Saturday with { Status = EventStatus.Cancelled }).IsToCome(before).Should().BeFalse();
        (Saturday with { IsDeleted = true }).IsToCome(before).Should().BeFalse();
    }
}
