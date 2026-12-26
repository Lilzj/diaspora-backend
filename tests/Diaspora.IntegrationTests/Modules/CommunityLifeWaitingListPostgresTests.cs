using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.EventSeriesTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Places that follow the organiser, on PostgreSQL (25 Dec 2026).
/// <para>
/// One save raises the limit of every date and lets people in from each queue, and another calls the dates off and gives
/// the places back page by page. What each case has to end in is in <see cref="CommunityLifeWaitingListTests"/>. Skipped
/// unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CommunityLifeWaitingListPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public CommunityLifeWaitingListPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_a_higher_limit_lets_people_in_and_calling_off_gives_the_places_back()
    {
        var organiser = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var holder = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var next = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var last = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

        var first = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var series = await organiser.SeriesAsync(first, Weekly(1, null, first.DayOfWeek), capacity: 1);
        var dates = (await Factory.DatesAsync(series)).Take(2).Select(row => row.Id).ToList();

        foreach (var date in dates)
        {
            await holder.AnswerAsync(date);
            await next.AnswerAsync(date);
            await last.AnswerAsync(date);
        }

        await organiser.SaveSeriesAsync(series, new { scope = "EntireSeries", capacity = 2 });

        foreach (var date in dates)
        {
            (await AnswersAsync(date)).Should().Equal(RsvpStatus.Going, RsvpStatus.Going, RsvpStatus.Waitlisted);
        }

        await organiser.SaveDateAsync(dates[0], new { status = "Cancelled" });
        (await AnswersAsync(dates[0])).Should().OnlyContain(status => status == RsvpStatus.Cancelled);
        (await AnswersAsync(dates[1])).Should().Equal(RsvpStatus.Going, RsvpStatus.Going, RsvpStatus.Waitlisted);

        (await organiser.Client.DeleteAsync($"{Series}/{series}")).IsSuccessStatusCode.Should().BeTrue();
        (await AnswersAsync(dates[1])).Should().OnlyContain(status => status == RsvpStatus.Cancelled);
        (await Factory.DatesAsync(series)).Should().OnlyContain(row => row.IsOff && row.Going == 0);

        async Task<List<RsvpStatus>> AnswersAsync(Guid date)
        {
            var answers = new List<RsvpStatus>();

            foreach (var person in new[] { holder, next, last })
            {
                answers.Add((await Factory.AnswerOfAsync(date, person.Id))!.Status);
            }

            return answers;
        }
    }
}
