using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.CommunityLife.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Realtime;
using Diaspora.Modules.Notifications.Infrastructure.Channels;
using Diaspora.Modules.Notifications.Persistence.Repositories;
using Diaspora.Modules.Notifications.Realtime;
using Diaspora.Persistence;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A reminder between the day it is planned and the day it comes (25 Dec 2026). It used to be in the inbox at
/// once, unread, in the words of a day that had not come: "Viewing today at 14:00", three days ahead.
/// <para>
/// The clock is moved for what the server does by itself, and is the real one again before anybody asks for
/// anything: an access token is checked against it too.
/// </para>
/// </summary>
public sealed class PlannedReminderTests : IdentityTestBase<PushRecordingWebApplicationFactory>
{
    private const string Inbox = "/api/v1/notifications";
    private const string ViewingReminder = "housing.viewing.reminder";

    /// <summary>Every list the inbox can be asked for.</summary>
    private static readonly string[] Lists =
        ["", "&unreadOnly=true", "&scope=all", "&scope=archived", "&scope=starred", "&scope=pinned"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PlannedReminderTests(PushRecordingWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Until_its_day_it_is_in_no_list_and_no_count()
    {
        var seeker = await SignInWithPhoneAsync();

        var reminder = await PlanAsync(seeker);

        (await EverywhereAsync(seeker)).Should().NotContain(reminder.Id);
        (await UnreadAsync(seeker)).Should().Be(1, "the viewing is agreed, and that is all the news there is");

        // The sweep that corrects a wrong figure counts the messages themselves, and has nothing to correct.
        var counted = await Factory.ReadAsync(db =>
            new NotificationRepository(db).CountForReconciliationAsync(UserId.From(seeker.Person.Id)));
        var stored = await StoredInboxAsync(seeker);
        (counted.Unread, counted.Total).Should().Be((stored.UnreadCount, stored.TotalCount));
    }

    [Fact]
    public async Task On_its_day_it_is_at_the_top_and_counted_and_on_the_phone_once()
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);

        // Written after the reminder was planned, and before it is due.
        Factory.Clock.MoveTo(reminder.DueAt.AddDays(-1));
        await PublishAsync(Reply(seeker));
        await ReachAsync(reminder.DueAt.AddMinutes(-1));

        (await EverywhereAsync(seeker)).Should().NotContain(reminder.Id);
        (await UnreadAsync(seeker)).Should().Be(2);
        Pushes(seeker, reminder).Should().BeEmpty();

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        var inbox = await ListAsync(seeker);
        var newest = inbox[0];
        newest.Id.Should().Be(reminder.Id);
        newest.IsRead.Should().BeFalse();
        newest.CreatedAt.Should().BeCloseTo(reminder.DueAt.AddMinutes(1), TimeSpan.FromMinutes(1));
        newest.KeptFor.Should().BeCloseTo(inbox[^1].KeptFor, TimeSpan.FromMinutes(5), "it is kept as long as any other");
        (await UnreadAsync(seeker)).Should().Be(3);
        Pushes(seeker, reminder).Should().ContainSingle();

        await ReachAsync(reminder.DueAt.AddMinutes(5));

        (await UnreadAsync(seeker)).Should().Be(3, "it comes once");
        Pushes(seeker, reminder).Should().ContainSingle();
    }

    [Fact]
    public async Task Reading_everything_before_its_day_does_not_use_it_up()
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);

        await ReadEverythingAsync(seeker);
        (await UnreadAsync(seeker)).Should().Be(0);

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        (await UnreadAsync(seeker)).Should().Be(1);
        (await ListAsync(seeker, "&unreadOnly=true")).Should().ContainSingle().Which.Id.Should().Be(reminder.Id);
    }

    /// <summary>Reading, archiving and deleting each lower a figure that it has not raised yet.</summary>
    [Fact]
    public async Task Nobody_can_open_or_change_it_before_its_day()
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);
        var address = $"{Inbox}/{reminder.Id}";

        var answers = new[]
        {
            await seeker.Person.Client.GetAsync(address),
            await seeker.Person.PostAsync($"{address}/read", new { }),
            await seeker.Person.PostAsync($"{address}/click", new { channel = "InApp" }),
            await seeker.Person.PostAsync($"{address}/archive", new { }),
            await seeker.Person.Client.DeleteAsync(address)
        };

        answers.Select(answer => answer.StatusCode).Should().OnlyContain(status => status == HttpStatusCode.NotFound);

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        (await UnreadAsync(seeker)).Should().Be(2);
        (await ListAsync(seeker))[0].Should().Match<Listed>(first => first.Id == reminder.Id && !first.IsRead);
    }

    [Fact]
    public async Task Every_message_is_on_one_page_whenever_the_reminder_comes()
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);
        await PublishAsync([.. Enumerable.Range(0, 5).Select(_ => Reply(seeker))]);

        var before = (await ListAsync(seeker)).ConvertAll(message => message.Id);
        before.Should().HaveCountGreaterThan(5).And.NotContain(reminder.Id);
        (await PagesAsync(seeker)).Should().Equal(before);

        // It comes while they are between the first page and the second.
        var (first, next) = await PageAsync(seeker, cursor: null);
        await ReachAsync(reminder.DueAt.AddMinutes(1));

        first.Concat(await PagesAsync(seeker, next)).Should().Equal(before);
        (await PagesAsync(seeker)).Should().Equal([reminder.Id, .. before]);
    }

    [Fact]
    public async Task One_called_off_before_its_day_is_never_seen()
    {
        var landlord = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        await landlord.LandlordAsync("Ama's Homes");
        var home = await landlord.HomeAsync("Two rooms near the market");

        var seeker = await SignInWithPhoneAsync();
        var viewing = await seeker.Person.AskToViewAsync(home);
        await landlord.AgreeAsync(viewing, DateTimeOffset.UtcNow.AddDays(3));
        await DeliverAsync();
        var reminder = await ReminderAsync(seeker);

        await landlord.CancelViewingAsync(viewing);
        await DeliverAsync();

        (await EverywhereAsync(seeker)).Should().NotContain(reminder.Id);
        var unread = await UnreadAsync(seeker);
        unread.Should().Be((await ListAsync(seeker, "&unreadOnly=true")).Count, "taking it back lowers nothing");

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        (await EverywhereAsync(seeker)).Should().NotContain(reminder.Id);
        (await UnreadAsync(seeker)).Should().Be(unread);
        Pushes(seeker, reminder).Should().BeEmpty();
    }

    /// <summary>
    /// Called off when it is due and a sweep has already read it. That it has come is saved before it is sent, and
    /// that save is refused.
    /// </summary>
    [Fact]
    public async Task One_called_off_on_its_way_out_is_not_sent()
    {
        var seeker = await SignInWithPhoneAsync();
        var viewing = Viewing(seeker, DateTimeOffset.UtcNow.AddDays(3));
        await PublishAsync(viewing);
        var reminder = await ReminderAsync(seeker);

        using var sweep = Factory.Services.CreateScope();
        var read = await sweep.ServiceProvider.GetRequiredService<INotificationRepository>()
            .GetAsync(NotificationId.From(reminder.Id));

        Factory.Clock.MoveTo(reminder.DueAt.AddSeconds(10));
        await CallOffAsync(viewing);
        var send = () => sweep.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().DeliverAsync(read!);

        await send.Should().ThrowAsync<ConcurrencyConflictException>();
        await ReachAsync(reminder.DueAt.AddMinutes(1));

        (await EverywhereAsync(seeker)).Should().NotContain(reminder.Id);
        Pushes(seeker, reminder).Should().BeEmpty();
    }

    /// <summary>
    /// Somebody who was only interested reads it, and says that they are going. Within an hour that is not news a
    /// second time, unless the event has moved since: the day it is on now has not had its reminder.
    /// </summary>
    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 2)]
    public async Task An_answer_changed_just_after_it_came_brings_another_only_for_a_new_day(int daysLater, int reminders)
    {
        var member = await SignInWithPhoneAsync();
        var gathering = Guid.NewGuid();
        var startsAt = DateTimeOffset.UtcNow.AddDays(3);

        await PublishAsync(Answer(member, gathering, "Interested", startsAt));
        await ReachAsync(startsAt.AddDays(-1).AddMinutes(1));

        Factory.Clock.MoveTo(startsAt.AddDays(-1).AddMinutes(20));
        await PublishAsync(Answer(member, gathering, "Going", startsAt.AddDays(daysLater)));
        await ReachAsync(startsAt.AddDays(daysLater - 1).AddMinutes(21));

        var planned = (await StoredAsync(member, "events.reminder")).ConvertAll(message => message.Id.Value);
        planned.Should().HaveCount(reminders);
        (await ListAsync(member)).Select(message => message.Id).Should().Contain(planned, "every one of them has come");
    }

    /// <summary>Agreed for two hours from now, when three hours before it has gone by.</summary>
    [Fact]
    public async Task One_that_is_due_already_does_not_wait()
    {
        var seeker = await SignInWithPhoneAsync();

        await Factory.PublishFactsAsync(Viewing(seeker, DateTimeOffset.UtcNow.AddHours(2)));
        await Factory.DrainOutboxAsync();

        (await ListAsync(seeker)).Should().Contain(message => message.Title.StartsWith("Viewing to", StringComparison.Ordinal));
        (await UnreadAsync(seeker)).Should().Be(2);
    }

    /// <summary>The app reads its list and its figure again when it is told of a message, so both have to have it by then.</summary>
    [Fact]
    public async Task A_phone_in_use_is_told_of_it_when_it_is_in_the_inbox()
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);
        await ReadEverythingAsync(seeker);

        Factory.Clock.MoveTo(reminder.DueAt.AddMinutes(1));

        using var scope = Factory.Services.CreateScope();
        var phone = new PhoneInUse(seeker.Person.Id, async () => (await StoredInboxAsync(seeker)).UnreadCount);
        var broadcaster = ActivatorUtilities.CreateInstance<RealtimeInboxBroadcaster>(scope.ServiceProvider, phone, phone);
        var channels = scope.ServiceProvider.GetServices<INotificationChannel>()
            .Where(channel => channel.Kind != NotificationChannelKind.InApp)
            .Append(new InAppNotificationChannel(broadcaster));

        await ActivatorUtilities
            .CreateInstance<NotificationDeliveryRunner>(scope.ServiceProvider, new NotificationChannelRegistry(channels))
            .RunAsync(batchSize: 500);

        phone.Heard.Should().Equal(
            (RealtimeEvents.NotificationReceived, reminder.Id, 1),
            (RealtimeEvents.InboxCountersChanged, null, 1));
    }

    /// <summary>
    /// Until 25 Dec 2026 a reminder was in the inbox, and counted, from the day it was planned, and its reader may
    /// have dealt with it since. On its day it is not news a second time, and the phone is told as it always was.
    /// </summary>
    [Theory]
    [InlineData("leaves it", 3, 1)]
    [InlineData("reads it", 2, 1)]
    [InlineData("archives it", 2, 1)]
    [InlineData("deletes it", 2, 0)]
    public async Task One_planned_the_old_way_stays_where_it_is(string whatTheReaderDoes, int unread, int pushes)
    {
        var seeker = await SignInWithPhoneAsync();
        var reminder = await PlanAsync(seeker);
        await KeepTheOldWayAsync(seeker, reminder);
        await PublishAsync(Reply(seeker));

        var address = $"{Inbox}/{reminder.Id}";
        var answer = whatTheReaderDoes switch
        {
            "reads it" => await seeker.Person.PostAsync($"{address}/read", new { }),
            "archives it" => await seeker.Person.PostAsync($"{address}/archive", new { }),
            "deletes it" => await seeker.Person.Client.DeleteAsync(address),
            _ => await seeker.Person.Client.GetAsync(address)
        };
        answer.IsSuccessStatusCode.Should().BeTrue();

        var before = await ListAsync(seeker, "&scope=all");
        (await UnreadAsync(seeker)).Should().Be(unread);

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        (await ListAsync(seeker, "&scope=all")).Should().Equal(before);
        (await UnreadAsync(seeker)).Should().Be(unread);
        Pushes(seeker, reminder).Should().HaveCount(pushes);
    }

    [Fact]
    public async Task One_planned_the_old_way_leaves_the_inbox_when_it_is_called_off()
    {
        var seeker = await SignInWithPhoneAsync();
        var viewing = Viewing(seeker, DateTimeOffset.UtcNow.AddDays(3));
        await PublishAsync(viewing);
        var reminder = await ReminderAsync(seeker);
        await KeepTheOldWayAsync(seeker, reminder);
        (await UnreadAsync(seeker)).Should().Be(2);

        await CallOffAsync(viewing);

        (await ListAsync(seeker)).Should().NotContain(message => message.Id == reminder.Id);
        (await UnreadAsync(seeker)).Should().Be(1);

        await ReachAsync(reminder.DueAt.AddMinutes(1));

        Pushes(seeker, reminder).Should().BeEmpty();
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    // ── What happens ─────────────────────────────────────────────────────────────────────────

    /// <summary>A member with a phone and nothing new in their inbox.</summary>
    private async Task<Member> SignInWithPhoneAsync()
    {
        var person = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var member = new Member(person, $"push-token-{Guid.NewGuid():N}");

        // What signing up sends is not under test: it is delivered and read before there is a phone.
        await DeliverAsync();
        await ReadEverythingAsync(member);

        await ListingsTestDriver.DataAsync(await person.Client.PutAsJsonAsync(
            $"{Inbox}/devices", new { token = member.PushToken, platform = "Android" }, JsonOptions));

        return member;
    }

    /// <summary>A viewing agreed for three days from now. Its reminder is due three hours before.</summary>
    private async Task<Reminder> PlanAsync(Member seeker)
    {
        await PublishAsync(Viewing(seeker, DateTimeOffset.UtcNow.AddDays(3)));

        return await ReminderAsync(seeker);
    }

    private static ViewingScheduledIntegrationEvent Viewing(Member seeker, DateTimeOffset at) => new()
    {
        ViewingId = Guid.NewGuid(),
        ListingId = Guid.NewGuid(),
        LandlordId = Guid.NewGuid(),
        SeekerUserId = seeker.Person.Id,
        ScheduledFor = at,
        DurationMinutes = 30,
        IsVirtual = false,
        ScheduledAt = DateTimeOffset.UtcNow
    };

    private static RsvpSubmittedIntegrationEvent Answer(
        Member member, Guid gathering, string status, DateTimeOffset startsAt) => new()
    {
        RsvpId = Guid.NewGuid(),
        CommunityEventId = gathering,
        AttendeeUserId = member.Person.Id,
        Status = status,
        PartySize = 1,
        GoingCount = 1,
        RespondedAt = DateTimeOffset.UtcNow,
        EventStartsAt = startsAt,
        EventTitle = "Independence Day picnic"
    };

    /// <summary>To a comment of its own each time, so that no two are one message.</summary>
    private static CommunityCommentAddedIntegrationEvent Reply(Member to) => new()
    {
        CommentId = Guid.NewGuid(),
        ContentType = "Post",
        ContentId = Guid.NewGuid(),
        AuthorId = Guid.NewGuid(),
        ParentCommentId = Guid.NewGuid(),
        ParentAuthorId = to.Person.Id,
        Depth = 1
    };

    private static async Task ReadEverythingAsync(Member member) =>
        await ListingsTestDriver.DataAsync(await member.Person.PostAsync($"{Inbox}/read-all", new { }));

    private async Task PublishAsync(params IIntegrationEvent[] facts)
    {
        await Factory.PublishFactsAsync(facts);
        await DeliverAsync();
    }

    /// <summary>What the server does by itself at that moment. The clock is the real one again afterwards.</summary>
    private async Task ReachAsync(DateTimeOffset moment)
    {
        Factory.Clock.MoveTo(moment);
        await DeliverAsync();
        Factory.Clock.Reset();
    }

    private async Task DeliverAsync()
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }

    private Task CallOffAsync(ViewingScheduledIntegrationEvent viewing) =>
        InScopeAsync(services => services.GetRequiredService<INotificationDispatcher>()
            .CallOffAsync(UserId.From(viewing.SeekerUserId), "Housing", "viewing", viewing.ViewingId.ToString()));

    private Task KeepTheOldWayAsync(Member member, Reminder reminder) => InScopeAsync(async services =>
    {
        await services.GetRequiredService<DiasporaDbContext>().Set<Notification>()
            .Where(message => message.Id == NotificationId.From(reminder.Id))
            .ExecuteUpdateAsync(row => row.SetProperty(message => message.Status, NotificationStatus.Queued));

        await services.GetRequiredService<InboxCounterService>()
            .RecordArrivalAsync(UserId.From(member.Person.Id), "housing", DateTimeOffset.UtcNow);
    });

    private async Task InScopeAsync(Func<IServiceProvider, Task> change)
    {
        using var scope = Factory.Services.CreateScope();

        await change(scope.ServiceProvider);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    // ── What the member finds ────────────────────────────────────────────────────────────────

    private static async Task<List<Listed>> ListAsync(Member member, string filter = "") =>
        Items(await member.Person.GetAsync($"{Inbox}?limit=100{filter}"));

    private static async Task<List<Guid>> EverywhereAsync(Member member)
    {
        var found = new List<Guid>();

        foreach (var list in Lists)
        {
            found.AddRange((await ListAsync(member, list)).Select(message => message.Id));
        }

        return found;
    }

    private static async Task<(List<Guid> Messages, string? Next)> PageAsync(Member member, string? cursor)
    {
        var after = cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}";
        var page = await member.Person.GetAsync($"{Inbox}?limit=2{after}");

        return (Items(page).ConvertAll(message => message.Id), page.GetProperty("nextCursor").GetString());
    }

    /// <summary>Everything, two at a time, from a page on.</summary>
    private static async Task<List<Guid>> PagesAsync(Member member, string? from = null)
    {
        var found = new List<Guid>();
        var next = from;

        do
        {
            (var page, next) = await PageAsync(member, next);
            found.AddRange(page);
        }
        while (next is not null);

        return found;
    }

    private static List<Listed> Items(JsonElement page) =>
        page.GetProperty("items").Deserialize<List<Listed>>(JsonOptions)!;

    /// <summary>The figure on the bell.</summary>
    private static async Task<int> UnreadAsync(Member member) =>
        (await member.Person.GetAsync($"{Inbox}/unread-count")).GetProperty("total").GetInt32();

    private IEnumerable<PushMessage> Pushes(Member member, Reminder reminder) =>
        Factory.Pushes.To(member.PushToken).Where(push => push.NotificationId == reminder.Id);

    // ── What is stored ───────────────────────────────────────────────────────────────────────

    private async Task<Reminder> ReminderAsync(Member seeker)
    {
        var message = (await StoredAsync(seeker, ViewingReminder)).Should().ContainSingle().Subject;

        return new Reminder(message.Id.Value, message.DeliveryFor(NotificationChannelKind.InApp)!.DeliverAfter);
    }

    private Task<List<Notification>> StoredAsync(Member member, string rule) =>
        Factory.ReadAsync(db => db.Set<Notification>().AsNoTracking()
            .Include(message => message.Deliveries)
            .Where(message => message.RecipientUserId == UserId.From(member.Person.Id) && message.RuleKey == rule)
            .ToListAsync());

    private Task<UserInbox> StoredInboxAsync(Member member) =>
        Factory.ReadAsync(db => db.Set<UserInbox>().AsNoTracking()
            .SingleAsync(inbox => inbox.UserId == UserId.From(member.Person.Id)));

    private sealed record Member(ListingPerson Person, string PushToken);

    private sealed record Reminder(Guid Id, DateTimeOffset DueAt);

    private sealed record Listed(Guid Id, string Title, bool IsRead, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt)
    {
        public TimeSpan KeptFor => ExpiresAt - CreatedAt;
    }

    /// <summary>
    /// The app, open on one member's phone. It notes what it is told, and the figure that was stored by then.
    /// </summary>
    private sealed class PhoneInUse(Guid member, Func<Task<int>> storedFigure) : IRealtimeNotifier, IRealtimeConnectionRegistry
    {
        public List<(string Event, Guid? Message, int Figure)> Heard { get; } = [];

        public bool IsEnabled => true;

        public Task<bool> IsConnectedAsync(UserId userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId.Value == member);

        public async Task SendToUserAsync(
            UserId userId, string eventName, object payload, CancellationToken cancellationToken = default) =>
            Heard.Add(payload is InboxCounters told
                ? (eventName, null, told.Total)
                : (eventName, ((RealtimeNotification)payload).Id, await storedFigure()));

        public Task SendToGroupAsync(
            string group, string eventName, object payload, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SendToGroupExceptAsync(
            string group, string exceptConnectionId, string eventName, object payload,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> AddAsync(RealtimeConnection connection, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RemoveAsync(string connectionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task TouchAsync(string connectionId, DateTimeOffset at, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RealtimeConnection>> ForUserAsync(
            UserId userId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<int> CountAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
