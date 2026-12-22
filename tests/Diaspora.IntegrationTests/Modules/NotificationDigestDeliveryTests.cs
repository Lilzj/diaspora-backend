using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.CommunityProgramme.V1.Events;
using Diaspora.Contracts.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Marketplace.V1.Events;
using Diaspora.Contracts.Providers.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Application.Delivery;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What reaches a member's phone when a push is held for their daily digest — 22 Dec 2026. Nothing did:
/// the digest was stored, and nothing sent it.
/// </summary>
public sealed class NotificationDigestDeliveryTests : IdentityTestBase<PushRecordingWebApplicationFactory>
{
    private const string SavedSearch = "automation.saved-search";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _category = $"bicycles-{Guid.NewGuid():N}";

    public NotificationDigestDeliveryTests(PushRecordingWebApplicationFactory factory) : base(factory) { }

    /// <summary>The rules whose push waits for the digest when a member has changed no setting.</summary>
    public static TheoryData<string> HeldRules => new()
    {
        SavedSearch,
        "trust.badge.awarded",
        "community.reply",
        "communities.volunteer.application.decided",
        "guides.featured",
        "provider.review.received"
    };

    [Theory]
    [MemberData(nameof(HeldRules))]
    public async Task A_push_held_for_the_digest_reaches_the_phone_by_the_next_morning(string rule)
    {
        var member = await SignInWithPhoneAsync();

        if (rule == SavedSearch)
        {
            await SaveSearchAsync();
        }

        var before = await InboxAsync(member.UserId, rule);

        await Factory.PublishFactsAsync(Fact(rule, member.UserId));
        await DeliverAsync();

        (await InboxAsync(member.UserId, rule)).Should().Be(before + 1, "the inbox was never the problem");

        await NextMorningAsync();

        (await DigestedAsync(member.UserId, rule)).Should().Be(before + 1, "the digest was put together");

        Factory.Pushes.To(member.PushToken).Should().NotBeEmpty("a digest nobody sends reaches nobody");
    }

    protected override void Dispose(bool disposing)
    {
        Factory.Clock.Reset();
        base.Dispose(disposing);
    }

    private async Task<Member> SignInWithPhoneAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(auth.Tokens.AccessToken);

        // What signing up sends is not under test, so it is over before there is a phone to receive it.
        await DeliverAsync();

        var token = $"push-token-{Guid.NewGuid():N}";

        await EnsureSuccessAsync(await HttpClient.PutAsJsonAsync(
            "/api/v1/notifications/devices", new { token, platform = "Android" }, JsonOptions));

        return new Member(auth.User.Id, token);
    }

    private async Task SaveSearchAsync() =>
        await EnsureSuccessAsync(await HttpClient.PostAsJsonAsync(
            "/api/v1/automations/saved-searches",
            new
            {
                subject = "marketplace",
                name = "Bicycles",
                criteria = JsonSerializer.Serialize(new { category = _category }, JsonOptions),
                alertsEnabled = true,
                alertFrequency = "instant",
                watchFor = new[] { "newMatch" }
            },
            JsonOptions));

    private static async Task EnsureSuccessAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

    /// <summary>What happened to the member, as its owning module publishes it.</summary>
    private IIntegrationEvent Fact(string rule, Guid userId) => rule switch
    {
        SavedSearch => Listing(_category),

        "trust.badge.awarded" => new BadgeAwardedIntegrationEvent
        {
            UserId = userId,
            Badge = "Community builder",
            AwardedAt = DateTimeOffset.UtcNow
        },

        "community.reply" => new CommunityCommentAddedIntegrationEvent
        {
            CommentId = Guid.NewGuid(),
            ContentType = "Post",
            ContentId = Guid.NewGuid(),
            AuthorId = Guid.NewGuid(),
            ParentCommentId = Guid.NewGuid(),
            ParentAuthorId = userId,
            Depth = 1
        },

        "communities.volunteer.application.decided" => new VolunteerApplicationDecidedIntegrationEvent
        {
            ApplicationId = Guid.NewGuid(),
            OpportunityId = Guid.NewGuid(),
            OrganizationId = Guid.NewGuid(),
            VolunteerUserId = userId,
            Decision = "Approved",
            DecidedAt = DateTimeOffset.UtcNow
        },

        "guides.featured" => new GuideFeaturedIntegrationEvent
        {
            GuideId = Guid.NewGuid(),
            Featured = true,
            ChangedBy = Guid.NewGuid(),
            ChangedAt = DateTimeOffset.UtcNow,
            AuthorUserId = userId
        },

        "provider.review.received" => new ProviderReviewReceivedIntegrationEvent
        {
            ReviewId = Guid.NewGuid(),
            ProviderId = Guid.NewGuid(),
            ReviewerId = Guid.NewGuid(),
            Rating = 5,
            HasBody = true,
            ReceivedAt = DateTimeOffset.UtcNow,
            OwnerUserId = userId
        },

        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "No fact is written for this rule.")
    };

    private static ListingPublishedIntegrationEvent Listing(string category)
    {
        var id = Guid.NewGuid();

        return new ListingPublishedIntegrationEvent
        {
            ListingId = id,
            SellerId = Guid.NewGuid(),
            SellerName = "Rose Hill Cycles",
            SellerType = "Individual",
            IsSellerVerified = false,
            Title = "Road bike",
            Slug = $"listing-{id:N}",
            CategoryKey = category,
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

    /// <summary>Every published fact reaches its consumers, and every message that is due goes out.</summary>
    private async Task DeliverAsync()
    {
        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        await scope.ServiceProvider.GetRequiredService<NotificationDeliveryRunner>().RunAsync(batchSize: 500);
    }

    /// <summary>
    /// The next time it is 08:00 or 08:30 for the member, whose zone is UTC and whose digest is due in that
    /// hour. At least five minutes from now, so that what just happened is behind it.
    /// </summary>
    private async Task NextMorningAsync()
    {
        var soonest = DateTimeOffset.UtcNow.AddMinutes(5);
        var eight = new DateTimeOffset(soonest.UtcDateTime.Date.AddHours(8), TimeSpan.Zero);

        Factory.Clock.MoveTo(
            new[] { eight, eight.AddMinutes(30), eight.AddDays(1) }.First(moment => moment >= soonest));

        await Factory.Services.GetServices<IHostedService>().OfType<NotificationDigestSweep>().Single().RunOnceAsync();
        await DeliverAsync();
    }

    private Task<int> InboxAsync(Guid userId, string rule)
    {
        var recipient = UserId.From(userId);

        return Factory.ReadAsync(context => context.Set<Notification>().CountAsync(
            notification => notification.RecipientUserId == recipient && notification.RuleKey == rule));
    }

    /// <summary>How many of the rule's messages are lines of a digest the member has.</summary>
    private async Task<int> DigestedAsync(Guid userId, string rule)
    {
        var recipient = UserId.From(userId);

        var digests = await Factory.ReadAsync(context => context.Set<NotificationDigest>()
            .Where(digest => digest.RecipientUserId == recipient)
            .ToListAsync());

        var lines = digests.SelectMany(digest => digest.Entries).Select(entry => entry.NotificationId).ToList();

        var messages = await Factory.ReadAsync(context => context.Set<Notification>()
            .Where(notification => notification.RecipientUserId == recipient && notification.RuleKey == rule)
            .Select(notification => notification.Id)
            .ToListAsync());

        return messages.Count(lines.Contains);
    }

    private sealed record Member(Guid UserId, string PushToken);
}
