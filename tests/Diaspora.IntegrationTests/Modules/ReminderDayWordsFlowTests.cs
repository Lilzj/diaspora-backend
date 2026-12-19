using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The viewing reminder end to end (19 Dec 2026): published by Housing, routed, rendered and stored
/// by the real dispatcher, for a member whose notification zone is Mauritius.
/// <para>
/// The unit suite renders the template from the moment it is given. This proves the dispatcher
/// gives it the moment the reminder arrives, three hours before the viewing, and not the moment it
/// was booked: without that, a viewing at 01:00 is "today" again in a reminder read at 22:00.
/// </para>
/// <para>
/// Three days ahead, so the reminder is scheduled rather than sent at once whatever the hour this
/// runs at. Each test has its own member, so the shared database's other rows do not matter.
/// </para>
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class ReminderDayWordsFlowTests : IntegrationTestBase
{
    private const string MauritiusZone = "Indian/Mauritius";

    private static readonly TimeZoneInfo Mauritius = TimeZoneInfo.FindSystemTimeZoneById(MauritiusZone);

    public ReminderDayWordsFlowTests(CustomWebApplicationFactory factory) : base(factory)
    {
        factory.EnsureDatabaseCreated();
    }

    [Theory]
    [InlineData(14, "Viewing today at 14:00")]
    [InlineData(1, "Viewing tomorrow at 01:00")]
    public async Task A_viewing_reminder_names_the_day_it_arrives_in_the_members_own_zone(int hour, string title)
    {
        var seeker = Guid.NewGuid();
        await LiveInMauritiusAsync(seeker);

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, Mauritius).DateTime);
        var local = today.AddDays(3).ToDateTime(new TimeOnly(hour, 0));
        var viewing = new DateTimeOffset(local, Mauritius.GetUtcOffset(local));

        await DispatchAsync(new ViewingScheduledIntegrationEvent
        {
            ViewingId = Guid.NewGuid(),
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            SeekerUserId = seeker,
            ScheduledFor = viewing,
            DurationMinutes = 30,
            IsVirtual = false,
            ScheduledAt = DateTimeOffset.UtcNow
        });

        var reminder = await NoticeAsync(seeker, NotificationTemplateKeys.HousingViewingReminder);

        reminder.Content.Title.Should().Be(title);
        reminder.Content.Body.Should().StartWith($"Your viewing is {title["Viewing ".Length..]}, your local time.");
    }

    /// <summary>The member's notification zone, as the app now sets it from the phone.</summary>
    private async Task LiveInMauritiusAsync(Guid member)
    {
        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<INotificationPreferenceRepository>().AddAsync(
            NotificationPreference.CreateDefault(
                NotificationPreferenceId.New(), UserId.From(member), DateTimeOffset.UtcNow, "en", MauritiusZone));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task DispatchAsync(Contracts.Events.IntegrationEvent published)
    {
        using (var scope = Factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>().PublishAsync(published);

            // A producer's own SaveChanges commits the aggregate and the message together. There is
            // no aggregate here, so this stands in for that commit.
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        await Factory.DrainOutboxAsync();
    }

    /// <summary>The member's notice from one template, read from a fresh scope.</summary>
    private async Task<Notification> NoticeAsync(Guid member, string templateKey)
    {
        using var scope = Factory.Services.CreateScope();

        var unread = await scope.ServiceProvider.GetRequiredService<INotificationInbox>()
            .ListUnreadAsync(UserId.From(member), 10);

        return unread.Should().ContainSingle(notification => notification.TemplateKey == templateKey).Subject;
    }
}
