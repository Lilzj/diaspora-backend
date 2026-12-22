using System.Globalization;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// When a member's daily push goes out: at their hour, on their own clock, and never while they sleep.
/// </summary>
public sealed class DailyPushTimeTests
{
    [Theory]
    [InlineData("Indian/Mauritius", "2026-12-22T19:00Z", "2026-12-23T04:00Z")]
    [InlineData("America/Toronto", "2026-12-22T12:00Z", "2026-12-22T13:00Z")]
    [InlineData("Pacific/Auckland", "2026-12-22T12:00Z", "2026-12-22T19:00Z")]
    [InlineData("UTC", "2026-12-22T07:59Z", "2026-12-22T08:00Z")]
    [InlineData("UTC", "2026-12-22T08:00Z", "2026-12-23T08:00Z")]
    public void It_goes_out_at_eight_where_the_member_is(string zone, string from, string expected)
    {
        Member(zone).NextDigestAfter(At(from)).Should().Be(At(expected));
    }

    [Fact]
    public void A_weekly_one_waits_for_its_day()
    {
        var member = Member("Indian/Mauritius");
        member.SetDigest(DigestFrequency.Weekly, 18, DayOfWeek.Friday);

        // Tuesday, and then a minute after Friday's.
        member.NextDigestAfter(At("2026-12-22T19:00Z")).Should().Be(At("2026-12-25T14:00Z"));
        member.NextDigestAfter(At("2026-12-25T14:01Z")).Should().Be(At("2027-01-01T14:00Z"));
    }

    [Fact]
    public void A_member_who_switched_it_off_has_none()
    {
        var member = Member("UTC");
        member.SetDigest(DigestFrequency.Off, 8, DayOfWeek.Monday);

        member.NextDigestAfter(At("2026-12-22T19:00Z")).Should().BeNull();
    }

    [Theory]
    [InlineData(22, 10, "2026-12-23T10:00Z")]
    [InlineData(22, 7, "2026-12-23T08:00Z")]
    [InlineData(6, 9, "2026-12-23T09:00Z")]
    public void It_waits_for_the_end_of_their_quiet_hours(int start, int end, string expected)
    {
        var member = Member("UTC");
        member.SetQuietHours(true, start, end);

        member.NextDigestAfter(At("2026-12-22T19:00Z")).Should().Be(At(expected));
    }

    /// <summary>At eleven in the evening, held until six the next morning: that is the next one, not a day later.</summary>
    [Fact]
    public void One_that_quiet_hours_moved_into_the_next_day_is_still_the_next_one()
    {
        var member = Member("UTC");
        member.SetDigest(DigestFrequency.Daily, 23, DayOfWeek.Monday);
        member.SetQuietHours(true, 22, 6);

        member.NextDigestAfter(At("2026-12-23T01:00Z")).Should().Be(At("2026-12-23T06:00Z"));
    }

    [Fact]
    public void A_zone_the_platform_does_not_know_is_read_as_utc()
    {
        var member = NotificationPreference.CreateDefault(
            NotificationPreferenceId.New(), UserId.New(), At("2026-12-01T00:00Z"), "en", "Nowhere/Atlantis");

        member.NextDigestAfter(At("2026-12-22T19:00Z")).Should().Be(At("2026-12-23T08:00Z"));
    }

    /// <summary>
    /// Paris, where the clocks go back during the night of 24 October 2026 and forward on 28 March 2027. The
    /// end of the night was worked out on the evening's clock, an hour early in the autumn and an hour late in
    /// the spring.
    /// </summary>
    [Theory]
    [InlineData("2026-10-24T21:00Z", "2026-10-25T06:00Z")]
    [InlineData("2027-03-27T22:00Z", "2027-03-28T05:00Z")]
    public void Quiet_hours_end_on_the_clock_of_that_morning(string evening, string seven)
    {
        var member = Member("Europe/Paris");
        member.SetQuietHours(true, 22, 7);

        member.AfterQuietHours(At(evening)).Should().Be(At(seven));
    }

    /// <summary>There is no 02:00 in Paris that morning, so it goes out at 03:00.</summary>
    [Fact]
    public void An_hour_the_clocks_skip_becomes_the_one_after_it()
    {
        var member = Member("Europe/Paris");
        member.SetDigest(DigestFrequency.Daily, 2, DayOfWeek.Monday);

        member.NextDigestAfter(At("2027-03-27T22:00Z")).Should().Be(At("2027-03-28T01:00Z"));
    }

    private static NotificationPreference Member(string zone)
    {
        var member = NotificationPreference.CreateDefault(
            NotificationPreferenceId.New(), UserId.New(), At("2026-12-01T00:00Z"));

        member.SetTimeZone(zone).IsSuccess.Should().BeTrue();

        return member;
    }

    private static DateTimeOffset At(string moment) =>
        DateTimeOffset.Parse(moment, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
}
