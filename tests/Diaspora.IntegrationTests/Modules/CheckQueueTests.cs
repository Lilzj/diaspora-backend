using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Trust.Contracts.V1.Responses;
using Diaspora.Modules.Trust.Domain;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What comes first in the reviewers' queue, and what counts as late — 24 Dec 2026.
/// <para>
/// A check that waits for the person kept the deadline of the review it had interrupted. It counted as overdue, and it
/// stood above every check that somebody on the team could decide.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class CheckQueueTests : TrustOutcomeTestBase
{
    public CheckQueueTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_check_that_waits_for_the_person_is_not_late_and_comes_after_what_the_team_can_decide()
    {
        var waiting = await AskedForMoreAsync(await NewcomerAsync());
        var open = await AskAboutACountryAsync(await NewcomerAsync(), "MU");
        await DueInAsync(waiting, days: -3);
        await DueInAsync(open, days: -1);

        var queue = await QueueAsync();
        Order(queue, waiting, open).Should().Equal(open, waiting);
        queue.Where(row => row.IsOverdue).Select(row => row.VerificationId)
            .Should().Contain(open).And.NotContain(waiting, "nobody on the team can move it");

        Order(await QueueAsync("&status=NeedMoreInfo"), waiting).Should().Equal(waiting);
        Order(await QueueAsync("&overdueOnly=true"), waiting, open).Should().Equal(open);
        Order(await QueueAsync("&overdueOnly=true&status=NeedMoreInfo"), waiting).Should().BeEmpty();
    }

    [Fact]
    public async Task Once_the_person_has_answered_the_check_takes_its_place_by_its_new_deadline()
    {
        var person = await NewcomerAsync();
        var answered = await AskedForMoreAsync(person);
        var waiting = await AskedForMoreAsync(await NewcomerAsync());
        var open = await AskAboutACountryAsync(await NewcomerAsync(), "MU");
        await DueInAsync(answered, days: -3);
        await DueInAsync(waiting, days: -2);
        await DueInAsync(open, days: 30);

        Order(await QueueAsync(), answered, waiting, open).Should().Equal(open, answered, waiting);

        (await AskAboutACountryAsync(person, "MU")).Should().Be(answered, "the same form is the answer");

        Order(await QueueAsync(), answered, waiting, open).Should().Equal(answered, open, waiting);
        Order(await QueueAsync("&overdueOnly=true"), answered).Should().BeEmpty("the reviewer has the whole time again");

        await DueInAsync(answered, days: -1);

        Order(await QueueAsync("&overdueOnly=true"), answered, waiting).Should().Equal(answered);
    }

    /// <summary>The list of the late ones and the mark on a row have one rule.</summary>
    [Fact]
    public async Task A_check_that_was_decided_late_is_not_listed_as_late()
    {
        var check = await AskAboutACountryAsync(await NewcomerAsync(), "MU");
        await DueInAsync(check, days: -1);
        await DecideAsync(check, Refuse);

        Order(await QueueAsync("&status=Rejected"), check).Should().Equal(check);
        Order(await QueueAsync("&status=Rejected&overdueOnly=true"), check).Should().BeEmpty();
    }

    private async Task<Guid> AskedForMoreAsync(Person person)
    {
        var check = await AskAboutACountryAsync(person, "MU");
        await DecideAsync(check, AskForMore);

        return check;
    }

    private async Task DueInAsync(Guid check, int days)
    {
        var id = VerificationRequestId.From(check);

        (await Factory.ReadAsync(db => db.Set<VerificationRequest>()
            .Where(request => request.Id == id)
            .ExecuteUpdateAsync(setters => setters.SetProperty(
                request => request.ReviewDueAt, (DateTimeOffset?)DateTimeOffset.UtcNow.AddDays(days))))).Should().Be(1);
    }

    /// <summary>These checks in the order in which the queue has them.</summary>
    private static IEnumerable<Guid> Order(IEnumerable<VerificationQueueItemResponse> queue, params Guid[] checks) =>
        queue.Select(row => row.VerificationId).Where(checks.Contains);

    /// <summary>The queue from its first row to its last: the suite shares one database.</summary>
    private async Task<IReadOnlyList<VerificationQueueItemResponse>> QueueAsync(string filters = "")
    {
        var reviewer = await ReviewerAsync();
        var rows = new List<VerificationQueueItemResponse>();
        Page read;

        do
        {
            read = await IdentityApiClient.ReadDataAsync<Page>(await reviewer.Client.GetAsync(
                $"{Verifications}/queue?pageSize=50&page={(rows.Count / 50) + 1}{filters}"));
            rows.AddRange(read.Items);
        }
        while (read.HasNextPage);

        return rows;
    }

    private sealed record Page
    {
        public required IReadOnlyList<VerificationQueueItemResponse> Items { get; init; }

        public required bool HasNextPage { get; init; }
    }
}
