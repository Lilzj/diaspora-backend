using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A changed pattern on a repeating event, on PostgreSQL (24 Dec 2026).
/// <para>
/// One save reads the dates, calls some of them off, gives their places back and writes new ones, and the page of
/// dates is ordered by an instant. What each case has to end in is in <see cref="CommunityLifeSeriesPatternTests"/>.
/// Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CommunityLifeSeriesPatternPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public CommunityLifeSeriesPatternPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// The clock here is the real one, so the series began eight weeks ago and what was over when it was written has
    /// stayed a draft.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_new_pattern_keeps_people_on_their_day_and_calls_off_the_weeks_between()
    {
        var organiser = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var stays = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var leaves = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var first = today.AddDays(-53);
        var series = await organiser.SeriesAsync(first, Weekly(1, null, first.DayOfWeek));

        var written = await Factory.DatesAsync(series);
        var next = written.Single(row => row.Day == first.AddDays(56));
        var between = written.Single(row => row.Day == first.AddDays(63));
        await stays.AnswerAsync(next.Id);
        await leaves.AnswerAsync(between.Id);

        await organiser.SaveSeriesAsync(series, new { scope = "EntireSeries", recurrence = Weekly(2, null, first.DayOfWeek) });
        await Factory.WriteFurtherDatesAsync();

        var dates = await Factory.DatesAsync(series);

        dates.Where(row => row.Day > today && !row.IsOff).Select(row => row.Day)
            .Should().Equal(Enumerable.Range(0, 13).Select(step => next.Day.AddDays(14 * step)));
        dates.Single(row => row.Id == next.Id).Should().Be(next with { Going = 1 });
        dates.Single(row => row.Id == between.Id).IsOff.Should().BeTrue();

        (await Factory.AnswerOfAsync(next.Id, stays.Id))!.Status.Should().Be(RsvpStatus.Going);
        (await Factory.AnswerOfAsync(between.Id, leaves.Id))!.Status.Should().Be(RsvpStatus.Cancelled);
        (await Factory.ToldAsync(between.Id, leaves.Id)).Should().Equal("events.cancelled");

        (await organiser.PagedDatesAsync(series, limit: 7)).Should().Equal(
            dates.ConvertAll(row => (row.Id, row.StartsAt)), "each date is served once, soonest first");
    }
}
