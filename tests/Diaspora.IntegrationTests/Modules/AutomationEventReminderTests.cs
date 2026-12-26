using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Automation.Domain.Automations;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Domain.Runs;
using Diaspora.Modules.Automation.Domain.Scheduling;
using Diaspora.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// "Remind me about events I am going to": the trigger <c>event.rsvpConfirmed</c> with the action
/// <c>reminder.schedule</c>.
/// <para>
/// It promises one reminder for each event that a member says they are going to, at the time they chose, for as
/// long as they are going and the automation is on. People answer over HTTP here, because the promise rests on
/// what CommunityLife really says about an answer.
/// </para>
/// </summary>
[Collection(SignalsCollection.Name)]
public sealed class AutomationEventReminderTests : PooledIdentityTestBase
{
    private const string Automations = "/api/v1/automations";
    private const string Events = "/api/v1/community-life/events";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public AutomationEventReminderTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Somebody_who_is_going_gets_one_reminder_at_the_time_they_chose()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync(offsetMinutes: 180);

        await AnswerAsync(gathering, "Going");
        await AnswerAsync(gathering, "Going");

        (await RemindersAsync(gathering)).Should().Equal(
            new ReminderDto("scheduled", 180, gathering.StartsAt.AddHours(-3)));
    }

    // ── Who is going ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Interest_alone_is_not_going()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        var automation = await RemindMeOfMyEventsAsync();

        await AnswerAsync(gathering, "Interested");

        (await RemindersAsync(gathering)).Should().BeEmpty();
        (await RunsAsync(automation)).Should().BeEmpty("they have registered for nothing");

        await AnswerAsync(gathering, "Going");

        (await RemindersAsync(gathering)).Should().ContainSingle();
    }

    [Fact]
    public async Task A_wait_for_a_place_is_not_going_until_there_is_one()
    {
        var gathering = await PublishEventAsync(capacity: 1);
        var holder = await BecomeSomebodyAsync();
        await AnswerAsync(gathering, "Going");

        var waiting = await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");

        (await RemindersAsync(gathering)).Should().BeEmpty("the one place was taken, so they wait");

        Api.Authenticate(holder.Token);
        await NotGoingAsync(gathering);
        Api.Authenticate(waiting.Token);

        (await RemindersAsync(gathering)).Should().ContainSingle("the place is theirs now");
    }

    // ── Who is not going any more ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData("they take the answer back")]
    [InlineData("they are only interested now")]
    public async Task The_reminder_goes_when_they_are_not_going_and_is_set_again_when_they_are(string how)
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");

        await (how == "they are only interested now"
            ? AnswerAsync(gathering, "Interested")
            : NotGoingAsync(gathering));

        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("cancelled");

        await AnswerAsync(gathering, "Going");

        (await RemindersAsync(gathering)).Should().Equal(
            new ReminderDto("scheduled", 60, gathering.StartsAt.AddHours(-1)));
    }

    [Fact]
    public async Task Somebody_else_who_is_still_going_keeps_theirs()
    {
        var gathering = await PublishEventAsync();
        var stillGoing = await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");

        await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");
        await NotGoingAsync(gathering);
        Api.Authenticate(stillGoing.Token);

        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("scheduled");
    }

    /// <summary>
    /// Messages can arrive twice, and the second time late. Each one comes twice here, and the withdrawal comes
    /// once more after they said they are going again.
    /// </summary>
    [Fact]
    public async Task An_old_withdrawal_that_comes_again_leaves_the_newer_answer_alone()
    {
        var member = await BecomeSomebodyAsync();
        await RemindMeOfMyEventsAsync();
        var gathering = new Gathering(Guid.NewGuid(), Midnight(inDays: 14));
        var began = DateTimeOffset.UtcNow.AddHours(-1);
        var first = Going(member.Id, gathering) with { OccurredAt = began };
        var withdrawal = Withdrawal(member.Id, gathering) with { OccurredAt = began.AddMinutes(1) };
        var second = Going(member.Id, gathering) with { OccurredAt = began.AddMinutes(2) };

        await DeliverTwiceAsync(first);
        await DeliverTwiceAsync(withdrawal);
        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("cancelled");

        await DeliverTwiceAsync(second);
        await DeliverTwiceAsync(withdrawal);
        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("scheduled");
    }

    /// <summary>
    /// Only the history says that an automation set a reminder, and history is kept for ninety days. Events are
    /// announced further ahead than that.
    /// </summary>
    [Fact]
    public async Task A_reminder_set_longer_ago_than_history_is_kept_still_goes_with_the_answer()
    {
        var gathering = await PublishEventAsync(inDays: 200);
        await BecomeSomebodyAsync();
        var automation = await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");
        await LetDaysPassAsync(gathering, automation, days: 100);

        await ClearOldHistoryAsync();
        await NotGoingAsync(gathering);

        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("cancelled");

        await ClearOldHistoryAsync();

        (await RunsAsync(automation)).Should().BeEmpty("nothing is waiting for it any more");
    }

    // ── An automation that is off ───────────────────────────────────────────────────────────

    /// <summary>
    /// Nothing in the app takes one reminder away, so one that still came could not be stopped by anybody.
    /// </summary>
    [Theory]
    [InlineData("PAUSED")]
    [InlineData("DISABLED")]
    [InlineData("DRAFT")]
    [InlineData("deleted")]
    public async Task Its_reminders_go_when_it_is_switched_off(string how)
    {
        var (near, far) = (await PublishEventAsync(), await PublishEventAsync(inDays: 30));
        await BecomeSomebodyAsync();
        var automation = await RemindMeOfMyEventsAsync();
        await AnswerAsync(near, "Going");
        await AnswerAsync(far, "Going");

        await (how == "deleted" ? DeleteAsync(automation) : SwitchAsync(automation, how));

        (await RemindersAsync(near)).Should().ContainSingle().Which.State.Should().Be("cancelled");
        (await RemindersAsync(far)).Should().ContainSingle().Which.State.Should().Be("cancelled");
    }

    /// <summary>Somebody has one reminder of each kind for an event, whoever asks for it.</summary>
    [Fact]
    public async Task A_reminder_that_two_automations_ask_for_stays_until_both_are_off()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        var (one, other) = (await RemindMeOfMyEventsAsync(), await RemindMeOfMyEventsAsync());
        await AnswerAsync(gathering, "Going");

        await SwitchAsync(one, "PAUSED");
        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("scheduled");

        await SwitchAsync(other, "PAUSED");
        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("cancelled");
    }

    /// <summary>
    /// The platform stopped the one that set it, and nobody asked for the reminder to go with it. So it is not
    /// for another automation to take it along, which never had to do with this event.
    /// </summary>
    [Fact]
    public async Task Switching_one_off_leaves_what_another_has_set()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        var stopped = await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");
        await LetThePlatformStopAsync(stopped);
        var another = await RemindMeOfMyEventsAsync();

        await SwitchAsync(another, "PAUSED");

        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("scheduled");
    }

    /// <summary>It has come, whatever they do now, and their list goes on saying so.</summary>
    [Fact]
    public async Task A_reminder_that_has_already_come_is_not_called_cancelled()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        var automation = await RemindMeOfMyEventsAsync();
        await AnswerAsync(gathering, "Going");
        await SendTheReminderAsync(gathering);

        await NotGoingAsync(gathering);
        await SwitchAsync(automation, "PAUSED");

        (await RemindersAsync(gathering)).Should().ContainSingle().Which.State.Should().Be("sent");
    }

    // ── A reminder of their own ─────────────────────────────────────────────────────────────

    /// <summary>Neither the answer nor the automation had a part in it, though the automation found one set.</summary>
    [Fact]
    public async Task A_reminder_that_they_set_by_hand_stays_whatever_they_answer_or_switch_off()
    {
        var gathering = await PublishEventAsync();
        await BecomeSomebodyAsync();
        var automation = await RemindMeOfMyEventsAsync(offsetMinutes: 60);
        await RemindMeByHandAsync(gathering, offsetMinutes: 60);
        await RemindMeByHandAsync(gathering, offsetMinutes: 180);
        await AnswerAsync(gathering, "Going");

        await NotGoingAsync(gathering);
        await SwitchAsync(automation, "PAUSED");

        (await RemindersAsync(gathering)).Should().BeEquivalentTo(
        [
            new ReminderDto("scheduled", 60, gathering.StartsAt.AddHours(-1)),
            new ReminderDto("scheduled", 180, gathering.StartsAt.AddHours(-3))
        ]);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────

    /// <summary>Registers somebody and acts as them from here on.</summary>
    private async Task<Person> BecomeSomebodyAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);
        return new Person(auth.User.Id, auth.Tokens.AccessToken);
    }

    /// <summary>An event that somebody else holds and everybody can find.</summary>
    private async Task<Gathering> PublishEventAsync(int inDays = 14, int? capacity = null)
    {
        Factory.EnsureDatabaseCreated();
        await BecomeSomebodyAsync();
        var startsAt = Midnight(inDays);

        var created = await ReadAsync<EventDto>(await HttpClient.PostAsJsonAsync(
            Events,
            new
            {
                title = $"Harvest supper {Guid.NewGuid():N}",
                summary = "An evening of food, music and conversation for the community.",
                categoryKey = "cultural-celebration",
                startsAt,
                endsAt = startsAt.AddHours(3),
                countryCode = "GB",
                cityName = "London",
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
                capacity
            }));

        await SucceedAsync(await HttpClient.PostAsJsonAsync($"{Events}/{created.EventId}/publish", new { }));
        await Factory.DrainOutboxAsync();

        return new Gathering(created.EventId, startsAt);
    }

    /// <summary>A whole second, so that it reads the same after a round trip.</summary>
    private static DateTimeOffset Midnight(int inDays) =>
        new(DateTime.UtcNow.Date.AddDays(inDays), TimeSpan.Zero);

    /// <summary>The ready-made automation, switched on. The app sends every setting as text.</summary>
    private async Task<string> RemindMeOfMyEventsAsync(int offsetMinutes = 60)
    {
        var parameters = new { offsetMinutes = offsetMinutes.ToString(CultureInfo.InvariantCulture) };

        var automation = await ReadAsync<AutomationDto>(await HttpClient.PostAsJsonAsync(
            Automations,
            new
            {
                name = "Remind me about events I am going to",
                trigger = new { key = "event.rsvpConfirmed" },
                conditions = Array.Empty<object>(),
                actions = new[]
                {
                    new { key = "reminder.schedule", parameters = JsonSerializer.Serialize(parameters) }
                },
                status = "ACTIVE",
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions));

        return automation.Id;
    }

    /// <summary>What the event's own page does.</summary>
    private async Task RemindMeByHandAsync(Gathering gathering, int offsetMinutes) =>
        await SucceedAsync(await HttpClient.PostAsJsonAsync(
            $"{Automations}/reminders",
            new
            {
                subjectKind = "event",
                subjectId = gathering.EventId,
                subjectTitle = "Harvest supper",
                subjectMoment = gathering.StartsAt,
                offsetMinutes,
                anchor = "start",
                timeZoneId = "Europe/London",
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions));

    private async Task SwitchAsync(string automation, string status) =>
        await SucceedAsync(await HttpClient.PatchAsJsonAsync(
            $"{Automations}/{automation}/status", new { status }, JsonOptions));

    private async Task DeleteAsync(string automation) =>
        await SucceedAsync(await HttpClient.DeleteAsync($"{Automations}/{automation}"));

    private async Task AnswerAsync(Gathering gathering, string status)
    {
        await SucceedAsync(await HttpClient.PutAsJsonAsync(
            $"{Events}/{gathering.EventId}/rsvp", new { status, partySize = 1 }, JsonOptions));

        await Factory.DrainOutboxAsync();
    }

    private async Task NotGoingAsync(Gathering gathering)
    {
        await SucceedAsync(await HttpClient.DeleteAsync($"{Events}/{gathering.EventId}/rsvp"));
        await Factory.DrainOutboxAsync();
    }

    private async Task<IReadOnlyList<ReminderDto>> RemindersAsync(Gathering gathering) =>
        await ReadAsync<IReadOnlyList<ReminderDto>>(await HttpClient.GetAsync(
            $"{Automations}/reminders?subjectKind=event&subjectId={gathering.EventId}"));

    private async Task<IReadOnlyList<RunDto>> RunsAsync(string automation) =>
        (await ReadAsync<PageDto<RunDto>>(await HttpClient.GetAsync(
            $"{Automations}/runs?automationId={automation}"))).Items;

    private static RsvpSubmittedIntegrationEvent Going(Guid member, Gathering gathering) => new()
    {
        RsvpId = Guid.NewGuid(),
        CommunityEventId = gathering.EventId,
        AttendeeUserId = member,
        Status = "Going",
        PartySize = 1,
        GoingCount = 1,
        RespondedAt = DateTimeOffset.UtcNow,
        EventStartsAt = gathering.StartsAt,
        EventTitle = "Harvest supper"
    };

    private static RsvpWithdrawnIntegrationEvent Withdrawal(Guid member, Gathering gathering) => new()
    {
        RsvpId = Guid.NewGuid(),
        CommunityEventId = gathering.EventId,
        AttendeeUserId = member,
        PartySize = 1,
        Reason = "WithdrawnByAttendee",
        GoingCount = 0,
        WithdrawnAt = DateTimeOffset.UtcNow
    };

    /// <summary>The outbox gives a message to its readers at least once, and this is the "at least".</summary>
    private async Task DeliverTwiceAsync<T>(T message)
        where T : IIntegrationEvent
    {
        for (var time = 0; time < 2; time++)
        {
            using var scope = Factory.Services.CreateScope();

            await scope.ServiceProvider.GetRequiredService<MediatR.IPublisher>()
                .Publish(new IntegrationEventNotification<T>(message));

            await scope.ServiceProvider.GetRequiredService<Diaspora.Domain.Abstractions.IUnitOfWork>()
                .SaveChangesAsync();
        }
    }

    /// <summary>Makes the answer, and what the automation did about it, that much older.</summary>
    private Task LetDaysPassAsync(Gathering gathering, string automation, int days)
    {
        var (then, id) = (DateTimeOffset.UtcNow.AddDays(-days), AutomationId.From(Guid.Parse(automation)));

        return ChangeStoredAsync(async database =>
        {
            await database.Set<AutomationRun>().Where(run => run.AutomationId == id)
                .ExecuteUpdateAsync(set => set.SetProperty(run => run.StartedAt, then));
            await database.Set<AutomationReminder>().Where(reminder => reminder.SubjectId == gathering.EventId)
                .ExecuteUpdateAsync(set => set.SetProperty(reminder => reminder.CreatedAt, then));
        });
    }

    private Task SendTheReminderAsync(Gathering gathering) =>
        ChangeStoredAsync(async database =>
            (await database.Set<AutomationReminder>().SingleAsync(reminder => reminder.SubjectId == gathering.EventId))
                .MarkSent(DateTimeOffset.UtcNow));

    private Task LetThePlatformStopAsync(string automation)
    {
        var id = AutomationId.From(Guid.Parse(automation));

        return ChangeStoredAsync(async database =>
            (await database.Set<AutomationDefinition>().SingleAsync(one => one.Id == id))
                .FlagForAttention("It kept failing.", disable: true, DateTimeOffset.UtcNow));
    }

    /// <summary>For what the platform does by itself, and does later than a test can wait.</summary>
    private async Task ChangeStoredAsync(Func<DiasporaDbContext, Task> change)
    {
        using var scope = Factory.Services.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();

        await change(database);
        await database.SaveChangesAsync();
    }

    /// <summary>What the sweep does with history that is older than it is kept.</summary>
    private async Task ClearOldHistoryAsync()
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<IAutomationRunRepository>()
            .DeleteOlderThanAsync(DateTimeOffset.UtcNow.AddDays(-90));
    }

    private static async Task SucceedAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response)
    {
        await SucceedAsync(response);
        return (await response.Content.ReadFromJsonAsync<Envelope<T>>(JsonOptions))!.Data;
    }

    private sealed record Person(Guid Id, string Token);

    private sealed record Gathering(Guid EventId, DateTimeOffset StartsAt);

    private sealed record Envelope<T>(T Data);

    private sealed record EventDto(Guid EventId);

    private sealed record AutomationDto(string Id);

    private sealed record ReminderDto(string State, int OffsetMinutes, DateTimeOffset? ScheduledFor);

    private sealed record PageDto<T>(IReadOnlyList<T> Items);

    private sealed record RunDto(string Status);
}
