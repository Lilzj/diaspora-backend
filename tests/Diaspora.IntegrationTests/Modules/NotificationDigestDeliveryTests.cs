using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.CommunityProgramme.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Application.Digests;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Digests;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What reaches a member's phone when a push waits for their daily one — 22 Dec 2026. Nothing did: the
/// digest was stored, and nothing sent it. The owner decided the same day that one push a day sums it up,
/// and that a saved search is pushed at once, but once an hour at most.
/// <para>
/// A test makes its requests first. Then it moves the clock to an evening, and from there to the hours that
/// matter: an access token is checked against the machine's own time.
/// </para>
/// </summary>
public sealed class NotificationDigestDeliveryTests : IdentityTestBase<PushRecordingWebApplicationFactory>
{
    private const string SavedSearch = "automation.saved-search";
    private const string BadgeAwarded = "trust.badge.awarded";
    private const string Reply = "community.reply";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _category = $"bicycles-{Guid.NewGuid():N}";

    public NotificationDigestDeliveryTests(PushRecordingWebApplicationFactory factory) : base(factory) { }

    /// <summary>The rules whose push waits for the daily one when a member has changed no setting.</summary>
    public static TheoryData<string> HeldRules => new()
    {
        SavedSearch,
        BadgeAwarded,
        Reply,
        "communities.volunteer.application.decided",
        "guides.featured",
        "provider.review.received"
    };

    [Theory]
    [MemberData(nameof(HeldRules))]
    public async Task A_push_held_for_the_digest_reaches_the_phone_the_next_morning(string rule)
    {
        var member = await SignInWithPhoneAsync();

        if (rule == SavedSearch)
        {
            await SaveSearchAsync("daily");
        }

        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(rule, member));

        var message = (await UnreadAsync(member)).Should().ContainSingle("the inbox was never the problem").Subject;
        message.RuleKey.Should().Be(rule);
        Pushes(member).Should().BeEmpty("it waits for the morning");

        await RunAtAsync(8);

        var push = Pushes(member).Should().ContainSingle("a digest nobody sends reaches nobody").Subject;
        push.Title.Should().Be(message.Content.Title, "one message keeps its own words");
        push.Route.Should().Be("/notifications");
        push.IsDigest.Should().BeTrue("the phone shows the daily push quietly");

        var digest = (await DigestsAsync(member)).Should().ContainSingle().Subject;
        digest.Status.Should().Be(DigestStatus.Sent);
        digest.Entries.Should().ContainSingle().Which.NotificationId.Should().Be(message.Id);
    }

    /// <summary>
    /// The app saves every search as "instant", and promises alerts as they happen. An automation that looks for
    /// something new and pushes promises the same (24 Dec 2026).
    /// </summary>
    [Theory]
    [InlineData(false, "New match for Bicycles")]
    [InlineData(true, "Bicycles for me")]
    public async Task What_looks_for_something_pushes_its_first_match_at_once_and_the_rest_of_the_hour_in_the_morning(
        bool isAutomation, string title)
    {
        var member = await SignInWithPhoneAsync();
        await (isAutomation ? AutomateAsync(title) : SaveSearchAsync("instant"));
        Factory.Clock.MoveTo(Evening);

        await PublishAsync(Listing("Road bike"));

        var first = Pushes(member).Should().ContainSingle().Subject;
        first.Title.Should().Be(title);
        first.Body.Should().Be("Road bike");
        first.IsDigest.Should().BeFalse("it did not wait");

        await PublishAsync(Listing("Child's bicycle"));
        await PublishAsync(Listing("Tandem"));

        (await UnreadAsync(member)).Should().HaveCount(3, "every match is in the inbox");
        Pushes(member).Should().ContainSingle("it is pushed once an hour at most");

        await RunAtAsync(8);

        var morning = Pushes(member).Skip(1).Should().ContainSingle().Subject;
        morning.Title.Should().Be("2 new notifications", "the first match has been announced already");
        morning.Body.Should().Be($"{title}, and 1 more.");
        morning.Route.Should().Be("/notifications");
        morning.IsDigest.Should().BeTrue();
    }

    [Fact]
    public async Task Several_messages_are_one_push_and_it_goes_out_once()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(BadgeAwarded, member));
        await PublishAsync(Fact(Reply, member));

        await RunAtAsync(8);

        Pushes(member).Should().ContainSingle().Which.Title.Should().Be("2 new notifications");

        await RunAtAsync(9);
        await RunAtAsync(8);

        Pushes(member).Should().ContainSingle("another pass, and another morning, find nothing waiting");
        (await DigestsAsync(member)).Should().ContainSingle().Which.Status.Should().Be(DigestStatus.Sent);
    }

    /// <summary>
    /// Two servers run side by side while a release goes out. This one has read what waits when the other
    /// does all of the work.
    /// </summary>
    [Fact]
    public async Task Two_servers_at_once_send_one_push()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(BadgeAwarded, member));
        await PublishAsync(Fact(Reply, member));
        MoveToNext(8);

        using (var scope = Factory.Services.CreateScope())
        {
            var generator = scope.ServiceProvider.GetRequiredService<IDigestGenerator>();
            var slower = ActivatorUtilities.CreateInstance<NotificationDigestRunner>(
                scope.ServiceProvider, new Overtaken(generator, RunSweepsAsync));

            var run = () => slower.RunAsync(UserId.From(member.UserId));

            await run.Should().ThrowAsync<ConcurrencyConflictException>();
        }

        await RunSweepsAsync();

        Pushes(member).Should().ContainSingle();
        (await DigestsAsync(member)).Should().ContainSingle("the slower one's is undone with the rest of its work");
    }

    /// <summary>It had left, and there was no server to write that down. One push fewer, and never one twice.</summary>
    [Fact]
    public async Task A_server_that_stops_while_sending_does_not_send_it_again()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));

        using var server = new CancellationTokenSource();
        Factory.Pushes.StopServerAfterNextTo(member.PushToken, server);
        MoveToNext(8);

        var run = () => RunSweepsAsync(server.Token);
        await run.Should().ThrowAsync<OperationCanceledException>();

        await RunSweepsAsync();
        await RunAtAsync(8);

        Pushes(member).Should().ContainSingle();
    }

    [Fact]
    public async Task One_that_the_provider_could_not_take_is_tried_again()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));
        Factory.Pushes.RefuseNextTo(member.PushToken);

        await RunAtAsync(8);

        Pushes(member).Should().BeEmpty();
        (await DigestsAsync(member)).Should().ContainSingle().Which.SentAt.Should().BeNull();

        await RunAtAsync(9);

        Pushes(member).Should().ContainSingle();
        (await DigestsAsync(member)).Should().ContainSingle().Which.Status.Should().Be(DigestStatus.Sent);
    }

    /// <summary>
    /// How it was kept until 22 Dec 2026: a push that was part of a digest from the start, though of none in
    /// particular, and every morning a digest that nobody was sent. Months of both are stored.
    /// </summary>
    [Fact]
    public async Task Nothing_from_before_goes_out()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(BadgeAwarded, member));
        await KeepAsBeforeAsync(member);

        await RunAtAsync(8);

        Pushes(member).Should().BeEmpty();

        // Nor is it counted with what comes afterwards.
        await PublishAsync(Fact(Reply, member));
        await RunAtAsync(8);

        Pushes(member).Should().ContainSingle().Which.Title.Should().NotContain("new notifications");
        (await DigestsAsync(member)).OrderBy(digest => digest.GeneratedAt).Select(digest => digest.Status)
            .Should().Equal(DigestStatus.Generated, DigestStatus.Sent);
    }

    [Fact]
    public async Task It_waits_for_the_end_of_the_members_quiet_hours()
    {
        var member = await SignInWithPhoneAsync();
        await ChangeSettingsAsync(member, settings => settings.SetQuietHours(true, 22, 10));
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));

        await RunAtAsync(8);
        Pushes(member).Should().BeEmpty();

        await RunAtAsync(10);
        Pushes(member).Should().ContainSingle();
    }

    [Fact]
    public async Task Do_not_disturb_keeps_it_for_another_morning()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));
        await ChangeSettingsAsync(member, settings => settings.SetDoNotDisturb(true));

        await RunAtAsync(8);
        Pushes(member).Should().BeEmpty();

        await ChangeSettingsAsync(member, settings => settings.SetDoNotDisturb(false));

        await RunAtAsync(8);
        Pushes(member).Should().ContainSingle();
    }

    /// <summary>Two countries whose clocks never change, so that the test means the same all year.</summary>
    [Theory]
    [InlineData("Indian/Mauritius", 4)]
    [InlineData("America/Bogota", 13)]
    public async Task It_goes_out_at_eight_on_the_members_own_clock(string zone, int hour)
    {
        var member = await SignInWithPhoneAsync();
        await ChangeSettingsAsync(member, settings => settings.SetTimeZone(zone));
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));

        await RunAtAsync(hour - 1);
        Pushes(member).Should().BeEmpty();

        await RunAtAsync(hour);
        Pushes(member).Should().ContainSingle();
    }

    /// <summary>Held for eight o'clock in UTC, which is three in the morning in Bogotá.</summary>
    [Fact]
    public async Task A_member_who_travels_overnight_gets_it_at_eight_where_they_are()
    {
        var member = await SignInWithPhoneAsync();
        Factory.Clock.MoveTo(Evening);
        await PublishAsync(Fact(Reply, member));
        await ChangeSettingsAsync(member, settings => settings.SetTimeZone("America/Bogota"));

        await RunAtAsync(8);
        Pushes(member).Should().BeEmpty();

        await RunAtAsync(13);
        Pushes(member).Should().ContainSingle();
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    /// <summary>Tomorrow at eight in the evening, UTC, which is the zone of a member who has set none.</summary>
    private static DateTimeOffset Evening => new(DateTime.UtcNow.Date.AddDays(1).AddHours(20), TimeSpan.Zero);

    private IReadOnlyList<PushMessage> Pushes(Member member) => Factory.Pushes.To(member.PushToken);

    /// <summary>A member with a phone and nothing new in their inbox.</summary>
    private async Task<Member> SignInWithPhoneAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        // What signing up sends is not under test: it is delivered and read before there is a phone.
        await DeliverAsync();
        await EnsureSuccessAsync(await HttpClient.PostAsync(
            new Uri("/api/v1/notifications/read-all", UriKind.Relative), content: null));

        var token = $"push-token-{Guid.NewGuid():N}";

        await EnsureSuccessAsync(await HttpClient.PutAsJsonAsync(
            "/api/v1/notifications/devices", new { token, platform = "Android" }, JsonOptions));

        return new Member(auth.User.Id, token);
    }

    private async Task SaveSearchAsync(string alertFrequency) =>
        await EnsureSuccessAsync(await HttpClient.PostAsJsonAsync(
            "/api/v1/automations/saved-searches",
            new
            {
                subject = "marketplace",
                name = "Bicycles",
                criteria = JsonSerializer.Serialize(new { category = _category }, JsonOptions),
                alertsEnabled = true,
                alertFrequency,
                watchFor = new[] { "newMatch" }
            },
            JsonOptions));

    private async Task AutomateAsync(string name) =>
        await EnsureSuccessAsync(await HttpClient.PostAsJsonAsync(
            "/api/v1/automations",
            new
            {
                name,
                trigger = new { key = "savedSearch.newMatch", parameters = """{"subject":"marketplace"}""" },
                conditions = new[] { new { key = "category", @operator = "equals", value = _category } },
                actions = new[] { new { key = "notify.push" } },
                status = "ACTIVE",
                idempotencyKey = Guid.NewGuid().ToString("N")
            },
            JsonOptions));

    private static async Task EnsureSuccessAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

    private async Task ChangeSettingsAsync(Member member, Action<NotificationPreference> change)
    {
        using var scope = Factory.Services.CreateScope();

        var preferences = scope.ServiceProvider.GetRequiredService<INotificationPreferenceRepository>();
        var settings = await preferences.GetOrCreateAsync(UserId.From(member.UserId));

        change(settings);
        preferences.Update(settings);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>What happened to the member, as its owning module publishes it.</summary>
    private IIntegrationEvent Fact(string rule, Member member) => rule switch
    {
        SavedSearch => Listing("Road bike"),

        BadgeAwarded => new BadgeAwardedIntegrationEvent
        {
            UserId = member.UserId,
            Badge = "Community builder",
            AwardedAt = DateTimeOffset.UtcNow
        },

        Reply => new CommunityCommentAddedIntegrationEvent
        {
            CommentId = Guid.NewGuid(),
            ContentType = "Post",
            ContentId = Guid.NewGuid(),
            AuthorId = Guid.NewGuid(),
            ParentCommentId = Guid.NewGuid(),
            ParentAuthorId = member.UserId,
            Depth = 1
        },

        "communities.volunteer.application.decided" => new VolunteerApplicationDecidedIntegrationEvent
        {
            ApplicationId = Guid.NewGuid(),
            OpportunityId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            VolunteerUserId = member.UserId,
            Decision = "Approved",
            DecidedAt = DateTimeOffset.UtcNow
        },

        "guides.featured" => new GuideFeaturedIntegrationEvent
        {
            GuideId = Guid.NewGuid(),
            Featured = true,
            ChangedBy = Guid.NewGuid(),
            ChangedAt = DateTimeOffset.UtcNow,
            AuthorUserId = member.UserId
        },

        "provider.review.received" => new ProviderReviewReceivedIntegrationEvent
        {
            ReviewId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            ReviewerId = Guid.NewGuid(),
            Rating = 5,
            HasBody = true,
            ReceivedAt = DateTimeOffset.UtcNow,
            OwnerUserId = member.UserId
        },

        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "No fact is written for this rule.")
    };

    private ListingPublishedIntegrationEvent Listing(string title)
    {
        var id = Guid.NewGuid();

        return new ListingPublishedIntegrationEvent
        {
            ListingId = id,
            SellerId = Guid.NewGuid(),
            SellerName = "Rose Hill Cycles",
            SellerType = "Individual",
            IsSellerVerified = false,
            Title = title,
            Slug = $"listing-{id:N}",
            CategoryKey = _category,
            Tags = [],
            ListingType = "Sale",
            Condition = "Used",
            IsPriceDisclosed = false,
            IsNegotiable = false,
            Quantity = 1,
            CountryCode = "MU",
            OffersPickup = true,
            OffersDelivery = false,
            OffersShipping = false,
            IsFirstPublication = true,
            PublishedAt = DateTimeOffset.UtcNow
        };
    }

    private async Task PublishAsync(IIntegrationEvent fact)
    {
        await Factory.PublishFactsAsync(fact);
        await DeliverAsync();
    }

    /// <summary>Every published fact reaches its consumers, and every message that is due goes out.</summary>
    private async Task DeliverAsync(CancellationToken cancellationToken = default)
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>()
            .RunAsync(batchSize: 500, cancellationToken);
    }

    /// <summary>What the server does by itself at the next minute past this hour, UTC.</summary>
    private async Task RunAtAsync(int hour)
    {
        MoveToNext(hour);
        await RunSweepsAsync();
    }

    private void MoveToNext(int hour)
    {
        var now = Factory.Clock.UtcNow;
        var moment = new DateTimeOffset(now.UtcDateTime.Date.AddHours(hour).AddMinutes(1), TimeSpan.Zero);

        Factory.Clock.MoveTo(moment > now ? moment : moment.AddDays(1));
    }

    private Task RunSweepsAsync() => RunSweepsAsync(CancellationToken.None);

    /// <summary>A new sweep every time, as after a restart, so nothing depends on what an old one remembers.</summary>
    private async Task RunSweepsAsync(CancellationToken cancellationToken)
    {
        using var sweep = ActivatorUtilities.CreateInstance<NotificationDigestSweep>(Factory.Services);

        await sweep.RunOnceAsync(cancellationToken);
        await DeliverAsync(cancellationToken);
    }

    /// <summary>
    /// Turns what waits for the member into what the platform kept before: each push folded into a digest
    /// with no id, and a digest that lists them.
    /// </summary>
    private async Task KeepAsBeforeAsync(Member member)
    {
        using var scope = Factory.Services.CreateScope();

        var services = scope.ServiceProvider;
        var recipient = UserId.From(member.UserId);
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var now = Factory.Clock.UtcNow;

        foreach (var message in await services.GetRequiredService<IHeldNotifications>().ListHeldAsync(recipient, 10))
        {
            message.FoldIntoDigest(Guid.NewGuid(), NotificationChannelKind.Push, Guid.Empty, now);
        }

        await unitOfWork.SaveChangesAsync();

        var digest = await services.GetRequiredService<IDigestGenerator>().GenerateAsync(new DigestRequest
        {
            RecipientUserId = recipient,
            Frequency = DigestFrequency.Daily,
            WindowStart = now.AddDays(-1),
            WindowEnd = now.AddMinutes(1)
        });

        digest.IsSuccess.Should().BeTrue();

        await unitOfWork.SaveChangesAsync();
    }

    private async Task<List<Notification>> UnreadAsync(Member member)
    {
        var recipient = UserId.From(member.UserId);

        var messages = await Factory.ReadAsync(context => context.Set<Notification>()
            .Where(message => message.RecipientUserId == recipient)
            .ToListAsync());

        return messages.FindAll(message => message.IsUnread);
    }

    private Task<List<NotificationDigest>> DigestsAsync(Member member)
    {
        var recipient = UserId.From(member.UserId);

        return Factory.ReadAsync(context => context.Set<NotificationDigest>()
            .Where(digest => digest.RecipientUserId == recipient)
            .ToListAsync());
    }

    private sealed record Member(Guid UserId, string PushToken);

    /// <summary>Lets another server finish the same work before this one goes on with it.</summary>
    private sealed class Overtaken(IDigestGenerator generator, Func<Task> otherServer) : IDigestGenerator
    {
        public async Task<Result<NotificationDigest>> GenerateAsync(
            DigestRequest request, CancellationToken cancellationToken = default)
        {
            await otherServer();

            return await generator.GenerateAsync(request, cancellationToken);
        }
    }
}
