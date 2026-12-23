using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Modules.Housing.Domain.Viewings;
using Diaspora.Modules.Notifications.Catalog.Rules;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A viewing that will not happen, over HTTP and through the real dispatcher — 22 Dec 2026, PR 5b.
/// <para>
/// <b>Calling one off told nobody.</b> The other side found out by opening their diary, or at the door, and the
/// reminder still went out three hours before. Each ending now reaches the person who did not cause it, and takes
/// the reminder back.
/// </para>
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingViewingEndingTests : PooledIdentityTestBase
{
    private const string Reminder = NotificationTemplateKeys.HousingViewingReminder;

    private static readonly string[] BeforeItEnded = [NotificationTemplateKeys.HousingViewingScheduled, Reminder];

    public HousingViewingEndingTests(CustomWebApplicationFactory factory) : base(factory)
    {
        factory.EnsureDatabaseCreated();
    }

    [Fact]
    public async Task A_viewing_the_landlord_calls_off_reaches_the_seeker_and_its_reminder_never_goes_out()
    {
        var (landlord, seeker, home, title) = await HomeAsync();
        var viewing = await seeker.AskToViewAsync(home);
        await landlord.AgreeAsync(viewing, DateTimeOffset.UtcNow.AddDays(3));
        await Factory.DrainOutboxAsync();

        var before = await ToldAsync(seeker);
        before.Select(notice => notice.TemplateKey).Should().BeEquivalentTo(BeforeItEnded);
        before.Single(notice => notice.TemplateKey == Reminder).IsWaiting.Should().BeTrue("it goes out three hours before");

        await landlord.CancelViewingAsync(viewing, "My sister is ill, call me on 5250 1234.");
        await Factory.DrainOutboxAsync();

        var after = await ToldAsync(seeker);
        var told = after.Should().ContainSingle(notice => notice.TemplateKey == "housing.viewing.cancelled").Subject;

        told.Title.Should().Be("Viewing cancelled");
        told.Body.Should().StartWith($"Your viewing of \"{title}\" on ").And.EndWith("You do not need to attend.");
        told.Body.Should().NotContain(landlord.Name).And.NotContain("My sister is ill", "a reason is theirs to give in person");
        told.Route.Should().Be($"/housing/{home}");

        after.Single(notice => notice.TemplateKey == Reminder).Should().Match<MemberNotice>(
            notice => notice.IsCalledOff && !notice.IsWaiting);
        (await ToldAsync(landlord)).Should().BeEmpty("they are the one who called it off");
    }

    [Fact]
    public async Task One_the_seeker_calls_off_reaches_the_landlord_and_nobody_is_reminded()
    {
        var (landlord, seeker, home, title) = await HomeAsync();
        var viewing = await seeker.AskToViewAsync(home);
        await landlord.AgreeAsync(viewing, DateTimeOffset.UtcNow.AddDays(3));
        await Factory.DrainOutboxAsync();

        await seeker.CancelViewingAsync(viewing);
        await Factory.DrainOutboxAsync();

        var told = (await ToldAsync(landlord)).Should().ContainSingle().Subject;

        told.TemplateKey.Should().Be("housing.viewing.cancelled.by-seeker");
        told.Body.Should().StartWith($"A visitor has cancelled their viewing of \"{title}\" on ")
            .And.NotContain(seeker.Name, "a message can be read on a locked phone, and the diary says who it was");

        var own = await ToldAsync(seeker);
        own.Select(notice => notice.TemplateKey).Should().BeEquivalentTo(BeforeItEnded, "they know");
        own.Single(notice => notice.TemplateKey == Reminder).IsCalledOff.Should().BeTrue();
    }

    /// <summary>
    /// Nothing was arranged, so "cancelled" would be wrong: the seeker is waiting for an answer, and this is it.
    /// </summary>
    [Fact]
    public async Task A_request_is_answered_when_it_is_declined_and_let_go_when_it_is_withdrawn()
    {
        var (landlord, seeker, home, title) = await HomeAsync();

        await landlord.CancelViewingAsync(await seeker.AskToViewAsync(home), "The host declined the request.");
        await Factory.DrainOutboxAsync();

        var declined = (await ToldAsync(seeker)).Should().ContainSingle().Subject;
        declined.TemplateKey.Should().Be("housing.viewing.request.declined");
        declined.Body.Should().Be($"Your request to view \"{title}\" was declined, so no viewing has been arranged.");
        (await ToldAsync(landlord)).Should().BeEmpty();

        await seeker.CancelViewingAsync(await seeker.AskToViewAsync(home));
        await Factory.DrainOutboxAsync();

        var withdrawn = (await ToldAsync(landlord)).Should().ContainSingle().Subject;
        withdrawn.TemplateKey.Should().Be("housing.viewing.request.withdrawn");
        withdrawn.Body.Should().Be($"A member has withdrawn their request to view \"{title}\". You do not need to answer it.");
        (await ToldAsync(seeker)).Should().ContainSingle("their own withdrawal is not news to them");
    }

    /// <summary>
    /// A second request for the same home, turned down within the hour, is a second answer. The platform keeps one
    /// message about one thing from arriving twice within the hour, and here the thing is the request, not the home.
    /// </summary>
    [Fact]
    public async Task Two_requests_for_one_home_are_two_answers()
    {
        var (landlord, seeker, home, _) = await HomeAsync();

        foreach (var _ in new[] { 1, 2 })
        {
            await landlord.CancelViewingAsync(await seeker.AskToViewAsync(home));
        }

        await Factory.DrainOutboxAsync();

        (await ToldAsync(seeker)).Should().HaveCount(2)
            .And.OnlyContain(notice => notice.TemplateKey == "housing.viewing.request.declined");
    }

    /// <summary>Called off to tidy the diary, a week later: nobody is standing outside, and nobody needs telling.</summary>
    [Fact]
    public async Task One_whose_time_has_passed_tells_nobody()
    {
        var (landlord, seeker, home, _) = await HomeAsync();
        var viewing = await seeker.AskToViewAsync(home);
        await landlord.AgreeAsync(viewing, DateTimeOffset.UtcNow.AddDays(3));
        await Factory.DrainOutboxAsync();

        await Factory.ChangeAsync(async db =>
        {
            var row = await db.Set<HousingViewing>().SingleAsync(candidate => candidate.Id == HousingViewingId.From(viewing));

            db.Entry(row).Reference(candidate => candidate.Window).TargetEntry!
                .Property(nameof(ViewingWindow.ConfirmedAt)).CurrentValue = DateTimeOffset.UtcNow.AddDays(-7);
        });

        await landlord.CancelViewingAsync(viewing);
        await Factory.DrainOutboxAsync();

        (await ToldAsync(seeker)).Select(notice => notice.TemplateKey).Should().BeEquivalentTo(BeforeItEnded);
        (await ToldAsync(landlord)).Should().BeEmpty();
    }

    /// <summary>Delivery is at least once, so the same fact can arrive again, and it is still one message.</summary>
    [Fact]
    public async Task The_same_ending_delivered_again_changes_nothing()
    {
        var seeker = Guid.NewGuid();
        var ended = new ViewingCompletedIntegrationEvent
        {
            ViewingId = Guid.NewGuid(),
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            SeekerUserId = seeker,
            Outcome = "Cancelled",
            WasNoShow = false,
            CompletedAt = DateTimeOffset.UtcNow,
            LandlordUserId = Guid.NewGuid(),
            CancelledBy = Guid.NewGuid(),
            ListingTitle = "Sunny flat in Quatre Bornes",
            ScheduledFor = DateTimeOffset.UtcNow.AddDays(2)
        };

        await Factory.DeliverAsync(ended);
        var first = await Factory.NoticesAsync(seeker);
        first.Should().ContainSingle();

        await Factory.DeliverAsync(ended);

        (await Factory.NoticesAsync(seeker)).Should().Equal(first);
    }

    private async Task<(ListingPerson Landlord, ListingPerson Seeker, Guid Home, string Title)> HomeAsync()
    {
        var landlord = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var seeker = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var title = $"Sunny flat {Guid.NewGuid():N}";

        await landlord.LandlordAsync("Capucines Lettings");
        var home = await landlord.HomeAsync(title);
        await Factory.DrainOutboxAsync();

        return (landlord, seeker, home, title);
    }

    /// <summary>What they were told about homes. A new account is sent other things on its first day.</summary>
    private async Task<List<MemberNotice>> ToldAsync(ListingPerson person) =>
        [.. (await Factory.NoticesAsync(person.Id))
            .Where(notice => notice.TemplateKey.StartsWith("housing.", StringComparison.Ordinal))];
}
