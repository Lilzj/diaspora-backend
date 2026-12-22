using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Community.V1.Events;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Guides.V1.Events;
using Diaspora.Contracts.Identity.V1.Events;
using Diaspora.Domain.Identity.Users;
using Diaspora.IntegrationTests.Common;
using Diaspora.Operations.Privacy;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Identity;

/// <summary>
/// Nothing is written about a member while they are being erased — 22 Dec 2026.
/// <para>
/// An erasure saves module by module and anonymises the account in the very last save. The events of the
/// earlier saves do not wait for it: a deployment's dispatcher delivers them within seconds, from a scope
/// that knows nothing of the erasure, while later modules are still working. Before the due date counted,
/// every writer such an event reached was told "a member like any other" and wrote the notification, the
/// signal, the reputation, and nothing came back for them.
/// </para>
/// <para>
/// So the outbox is delivered here in the middle of the platform's own erasure, by one more provider in
/// the Media stage: after every content module has saved and before the account goes. The other providers,
/// their order and the service running them are the platform's. Identity's own cannot finish on SQLite,
/// which has no sequence to draw the placeholder number from; it runs after everything this is about.
/// </para>
/// </summary>
[Collection(IdentityCollection.Name)]
public sealed class ErasureInProgressTests : PooledIdentityTestBase
{
    public ErasureInProgressTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Events_delivered_while_the_erasure_is_still_running_write_nothing_about_the_member()
    {
        var leaving = await MemberWithAPostAsync();
        var waiting = await MemberWithAPostAsync();
        await Factory.DrainOutboxAsync();

        (await Factory.FootprintAsync(leaving.Id)).ReputationEvents.Should().BeGreaterThan(0, "the post was paid for");

        await Factory.DeletionDueAtAsync(leaving.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.DeletionDueAtAsync(waiting.Id, DateTimeOffset.UtcNow.AddDays(20));

        var probe = new DeliversInTheMiddle(Factory, leaving, waiting);

        using (var scope = Factory.Services.CreateScope())
        {
            // The platform's erasure and its providers, and one more.
            IEnumerable<IDataErasureProvider> providers =
                [.. scope.ServiceProvider.GetServices<IDataErasureProvider>(), probe];

            var receipt = await ActivatorUtilities
                .CreateInstance<AccountErasureService>(scope.ServiceProvider, providers)
                .EraseAsync(leaving.Id);

            receipt.Failures.Should().Equal(["Identity"],
                "everything else ran, and Identity needs a PostgreSQL sequence");
        }

        // The delivery happened where it was meant to: after the content, before the account.
        probe.Asked.Should().Be(1);
        probe.AccountWasAnonymised.Should().BeFalse("the account is the last thing an erasure saves");
        probe.RaisedByTheErasure.Should().Contain(nameof(CommunityPostRemovedIntegrationEvent),
            "Community had already saved the removal of the member's post");

        // The member still waiting can come back, and what happened to them was recorded.
        probe.WaitingAfter.Notifications.Should().BeGreaterThan(probe.WaitingBefore.Notifications);
        probe.WaitingAfter.Signals.Should().BeGreaterThan(probe.WaitingBefore.Signals);
        probe.WaitingAfter.CreatorActivity.Should().BeGreaterThan(probe.WaitingBefore.CreatorActivity);
        probe.WaitingAfter.ReputationEvents.Should().Be(probe.WaitingBefore.ReputationEvents + 2,
            "their guide was paid for and their removed post's award taken back");

        // The same events about the member being erased wrote nothing.
        probe.LeavingAfter.Should().Be(probe.LeavingBefore);

        // Nor does anything still queued when the erasure ends.
        await Factory.DrainOutboxAsync();
        (await Factory.FootprintAsync(leaving.Id)).Should().Be(probe.LeavingBefore);
    }

    /// <summary>A verified member with one published post.</summary>
    private async Task<(Guid Id, Guid Post)> MemberWithAPostAsync()
    {
        var (_, member) = await RegisterVerifiedMemberAsync();
        Api.Authenticate(member.Tokens.AccessToken);

        var response = await HttpClient.PostAsJsonAsync("/api/v1/community/posts",
            new { body = "Is the passport office open on Saturday?", category = "Traffic", urgency = "Normal", publish = true });
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return (member.User.Id, body.RootElement.GetProperty("data").GetProperty("postId").GetGuid());
    }

    /// <summary>
    /// A provider that erases nothing. When its turn comes it does what the dispatcher does in a
    /// deployment while an erasure runs: delivers what is queued, from scopes of its own.
    /// </summary>
    private sealed class DeliversInTheMiddle(
        CustomWebApplicationFactory factory, (Guid Id, Guid Post) leaving, (Guid Id, Guid Post) waiting)
        : IDataErasureProvider
    {
        public int Asked { get; private set; }

        public bool? AccountWasAnonymised { get; private set; }

        public IReadOnlyList<string> RaisedByTheErasure { get; private set; } = [];

        public MemberFootprint LeavingBefore { get; private set; } = default!;

        public MemberFootprint LeavingAfter { get; private set; } = default!;

        public MemberFootprint WaitingBefore { get; private set; } = default!;

        public MemberFootprint WaitingAfter { get; private set; } = default!;

        public string Module => "Dispatcher";

        /// <summary>After every content provider, before the account.</summary>
        public ErasureStage Stage => ErasureStage.Media;

        public Task<IReadOnlyList<ErasureResult>> PreviewAsync(
            Guid userId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ErasureResult>>([]);

        public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
            Guid userId, CancellationToken cancellationToken = default)
        {
            Asked++;

            var id = UserId.From(userId);
            AccountWasAnonymised = (await factory.ReadAsync(db => db.Set<User>().IgnoreQueryFilters().AsNoTracking()
                .FirstAsync(user => user.Id == id, cancellationToken))).IsAnonymized;

            RaisedByTheErasure = [.. (await factory.PendingOutboxAsync(limit: 500))
                .Select(message => message.EventType.Split('.')[^1])
                .Distinct()];

            LeavingBefore = await factory.FootprintAsync(leaving.Id);
            WaitingBefore = await factory.FootprintAsync(waiting.Id);

            // The erasure has raised the removal of the member's post itself. The same about the member
            // still waiting, whose post nothing removed, and three more facts about each, as any module may
            // raise while this one is being erased.
            await factory.PublishFactsAsync(new CommunityPostRemovedIntegrationEvent
            {
                PostId = waiting.Post,
                AuthorId = waiting.Id,
                Reason = "deleted"
            });

            foreach (var member in new[] { leaving.Id, waiting.Id })
            {
                await factory.PublishFactsAsync(
                    new UserAccessStateChangedIntegrationEvent
                    {
                        UserId = member,
                        FromState = "Verified",
                        ToState = "Suspended",
                        Reason = "PolicyViolation"
                    },
                    new SubscriptionEndedIntegrationEvent
                    {
                        SubscriptionId = Guid.NewGuid(),
                        SubscriberUserId = member,
                        PlanCode = "creator-plus",
                        Tier = "Plus",
                        Status = "Cancelled",
                        Reason = "Account erased",
                        EndedAt = DateTimeOffset.UtcNow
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

            await factory.DrainOutboxAsync();

            LeavingAfter = await factory.FootprintAsync(leaving.Id);
            WaitingAfter = await factory.FootprintAsync(waiting.Id);

            return [];
        }
    }
}
