using Diaspora.Contracts.Events;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Domain.Inboxes;
using Diaspora.Modules.Notifications.Domain.Notifications;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.ValueObjects;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Nothing is written about a member after their erasure — 21 Dec 2026.
/// <para>
/// Events about a member reach the modules after their erasure has run: the access state the erasure
/// changed, content another module removed with them, a guide whose publication outlived its author. Five
/// writers answered them with fresh rows about somebody the platform no longer holds anything about — a
/// notification, a recommendation signal, reputation, a creator record opened "on first activity", an inbox
/// counted back into existence. Each now asks whether the member was erased. Every test here also sends the
/// same events about a member who was not, through the outbox, so each assertion of "nothing" is about a
/// path that does write.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class NothingRecreatedAfterErasureTests : PooledIdentityTestBase
{
    public NothingRecreatedAfterErasureTests(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>
    /// Members who registered and did not verify their phone, so Trust holds nothing about either yet: what
    /// Trust writes here is what these events make it write, profiles included.
    /// </summary>
    [Fact]
    public async Task Events_about_an_erased_member_write_nothing_where_they_write_for_anybody_else()
    {
        var erased = await UnverifiedMemberAsync();
        var control = await UnverifiedMemberAsync();

        // Registration's own deliveries first, then the erasure and its own.
        await Factory.DrainOutboxAsync();
        await Factory.EraseAccountAsync(erased);
        await Factory.DrainOutboxAsync();

        var erasedBefore = await Factory.FootprintAsync(erased);
        var controlBefore = await Factory.FootprintAsync(control);

        foreach (var member in new[] { erased, control })
        {
            await PublishAsync(
                SubscriptionEnded(member),
                new UserAccessStateChangedIntegrationEvent
                {
                    UserId = member,
                    FromState = "LimitedAccess",
                    ToState = "Suspended",
                    Reason = "PolicyViolation"
                },
                new GuidePublishedIntegrationEvent
                {
                    GuideId = Guid.NewGuid(),
                    Slug = $"moving-to-leeds-{Guid.NewGuid():N}",
                    Title = "Moving to Leeds",
                    CategoryKey = "relocation",
                    Tags = [],
                    CountryCode = "GB",
                    Language = "en",
                    AuthorId = member,
                    Version = 1,
                    IsFirstPublication = true,
                    PublishedAt = DateTimeOffset.UtcNow
                });
        }

        await Factory.DrainOutboxAsync();

        var controlAfter = await Factory.FootprintAsync(control);

        // The paths write, for a member who is still here.
        controlAfter.Notifications.Should().BeGreaterThan(controlBefore.Notifications, "the dispatcher wrote the subscription notice");
        controlAfter.Signals.Should().BeGreaterThan(controlBefore.Signals, "the signal store recorded the access change");
        controlBefore.TrustProfiles.Should().Be(0, "an unverified member has given Trust nothing to hold");
        controlAfter.TrustProfiles.Should().Be(1, "Trust opened a profile to score the guide");
        controlAfter.ReputationProfiles.Should().Be(1);
        controlAfter.ReputationEvents.Should().BeGreaterThan(controlBefore.ReputationEvents, "the guide was scored");
        controlAfter.TrustTimeline.Should().BeGreaterThan(controlBefore.TrustTimeline);
        controlAfter.CreatorActivity.Should().BeGreaterThan(controlBefore.CreatorActivity, "Creator recorded the guide");

        // And they write nothing for a member who has gone.
        (await Factory.FootprintAsync(erased)).Should().Be(erasedBefore);
        erasedBefore.TrustProfiles.Should().Be(0, "nothing was opened for them, so the provisioner's refusal is what is tested");
    }

    [Fact]
    public async Task An_inbox_is_not_counted_back_into_existence_for_an_erased_member()
    {
        var erased = (await RegisterAndVerifyAsync()).Auth.User.Id;
        var control = (await RegisterAndVerifyAsync()).Auth.User.Id;

        // A message for each, so each has an inbox and something to delete from it.
        foreach (var member in new[] { erased, control })
        {
            await PublishAsync(SubscriptionEnded(member));
        }

        await Factory.DrainOutboxAsync();
        await Factory.EraseAccountAsync(erased);
        await Factory.DrainOutboxAsync();

        foreach (var member in new[] { erased, control })
        {
            // As a module's own erasure would: the inbox goes...
            using (var scope = Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
                var id = UserId.From(member);

                db.Set<UserInbox>().RemoveRange(await db.Set<UserInbox>().Where(inbox => inbox.UserId == id).ToListAsync());
                await db.SaveChangesAsync();
            }

            // ...then a message is deleted the ordinary way, and its event settles the counters.
            using (var scope = Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
                var id = UserId.From(member);

                db.Remove(await db.Set<Notification>().FirstAsync(notification => notification.RecipientUserId == id));
                await db.SaveChangesAsync();
            }
        }

        (await Factory.FootprintAsync(control)).Inboxes.Should().Be(1, "deleting a message settles the counters, making the inbox");
        (await Factory.FootprintAsync(erased)).Inboxes.Should().Be(0, "but not for somebody who has gone");
    }

    /// <summary>
    /// An event the dispatcher answers with a message about a subject of its own, so no earlier message
    /// about the account — registration leaves several — can de-duplicate it away.
    /// </summary>
    private static SubscriptionEndedIntegrationEvent SubscriptionEnded(Guid member) => new()
    {
        SubscriptionId = Guid.NewGuid(),
        SubscriberUserId = member,
        PlanCode = "creator-plus",
        Tier = "Plus",
        Status = "Cancelled",
        Reason = "Account erased",
        EndedAt = DateTimeOffset.UtcNow
    };

    private async Task PublishAsync(params IIntegrationEvent[] events)
    {
        using var scope = Factory.Services.CreateScope();

        var publisher = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();

        foreach (var integrationEvent in events)
        {
            await publisher.PublishAsync(integrationEvent);
        }

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>A member who registered and never verified the phone, by identifier.</summary>
    private async Task<Guid> UnverifiedMemberAsync()
    {
        var phone = await RegisterAsync();

        using var scope = Factory.Services.CreateScope();

        var user = await scope.ServiceProvider.GetRequiredService<IUserRepository>()
            .GetByPhoneNumberAsync(PhoneNumber.Create(phone));

        return user!.Id.Value;
    }
}
