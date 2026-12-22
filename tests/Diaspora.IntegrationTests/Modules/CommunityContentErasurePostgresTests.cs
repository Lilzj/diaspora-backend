using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Analytics.Application.Services;
using Diaspora.Modules.Analytics.Domain.Events;
using Diaspora.Modules.Community.Domain.Bookmarks;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Follows;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Members;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Community.Domain.Reactions;
using Diaspora.Modules.Conversations.Domain.Conversations;
using Diaspora.Modules.Conversations.Domain.Enums;
using Diaspora.Modules.Conversations.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Votes;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PR 4a's four providers — Analytics, Community, Conversations and Guides — run by the platform's own
/// account erasure on PostgreSQL (21 Dec 2026).
/// <para>
/// The SQLite suite proves what each provider does; this proves the platform's erasure can run them
/// where the platform runs, in one scope with every other module, Identity last. Their reads lean on
/// translations SQLite and PostgreSQL make differently — a comment subtree by path prefix, typed
/// identifiers matched against lists, a mention searched inside a post's owned rows, a participant
/// inside a conversation's — and a provider that throws is reported as a failure and carried past, so
/// only a test that reads the receipt sees it. Skipped unless <see cref="PostgresTestDatabase"/> names a
/// migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CommunityContentErasurePostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private static readonly string[] Modules = ["Analytics", "Community", "Conversations", "Guides"];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public CommunityContentErasurePostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task The_platforms_erasure_runs_all_four_providers_on_postgres_and_leaves_nothing()
    {
        var member = await MemberAsync();
        var other = await MemberAsync();

        var seeded = await SeedAsync(member, other);

        using (var scope = Factory.Services.CreateScope())
        {
            var preview = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>()
                .PreviewAsync(member.Id);

            preview.Failures.Should().NotContain(Modules,
                "every provider's preview runs on PostgreSQL; failures were {0}", string.Join(", ", preview.Failures));
            preview.ModulesWithoutErasureProvider.Should().NotContain(Modules);

            foreach (var module in Modules)
            {
                preview.Results.Should().Contain(result => result.Module == module && result.Outcome != ErasureOutcome.NothingHeld,
                    "the member holds something in {0}", module);
            }
        }

        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            receipt = await scope.ServiceProvider.GetRequiredService<IAccountErasureService>().EraseAsync(member.Id);

            // The caller's save, as the sweep makes it after the service returns.
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().NotContain(Modules,
            "every provider's erasure runs on PostgreSQL; failures were {0}", string.Join(", ", receipt.Failures));

        receipt.Results.Should().Contain(result => result.Module == "Community" && result.DataSet == "comments others replied to"
            && result.Outcome == ErasureOutcome.Anonymized && result.RecordsAffected == 1);
        receipt.Results.Should().Contain(result => result.Module == "Conversations" && result.DataSet == "conversations"
            && result.Outcome == ErasureOutcome.Anonymized && result.RecordsAffected == 1);

        await Factory.DrainOutboxAsync();

        using (var scope = Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
            var id = UserId.From(member.Id);

            (await db.Set<CommunityPost>().IgnoreQueryFilters().CountAsync(row => row.AuthorId == id)).Should().Be(0);
            (await db.Set<Comment>().CountAsync(row => row.AuthorId == id && row.Body.Value != Comment.ErasedBody)).Should().Be(0);
            (await db.Set<Comment>().CountAsync(row => row.Id == seeded.Reply)).Should().Be(1, "the reply beneath the placeholder stays");
            (await db.Set<Reaction>().CountAsync(row => row.UserId == id)).Should().Be(0);
            (await db.Set<CommunityBookmark>().CountAsync(row => row.UserId == id)).Should().Be(0);
            (await db.Set<Follow>().CountAsync(row => row.FollowerId == id)).Should().Be(0);
            (await db.Set<CommunityMember>().Where(row => row.UserId == id).Select(row => row.DisplayName).SingleAsync())
                .Should().Be("Deleted member");

            var conversation = await db.Set<Conversation>().IgnoreQueryFilters()
                .SingleAsync(row => row.Id == seeded.Conversation);
            conversation.Status.Should().Be(ConversationStatus.Closed);
            conversation.ParticipantFor(id)!.LeftAt.Should().NotBeNull();

            (await db.Set<Guide>().IgnoreQueryFilters().CountAsync(row => row.AuthorId == id)).Should().Be(0);
            (await db.Set<GuideVote>().CountAsync(row => row.VoterId == id)).Should().Be(0);

            var key = scope.ServiceProvider.GetRequiredService<AnalyticsActorHasher>().Hash(member.Id);
            (await db.Set<AnalyticsEvent>().CountAsync(row => row.ActorKey == key)).Should().Be(0);
        }
    }

    private sealed record Member(Guid Id, HttpClient Client);

    private sealed record Seeded(CommentId Reply, ConversationId Conversation);

    /// <summary>Something in each of the four modules, through the routes that write it.</summary>
    private async Task<Seeded> SeedAsync(Member member, Member other)
    {
        // Community: a post of theirs, a comment someone answers, a reaction, a bookmark and a follow.
        var others = await PostIdAsync(other.Client, "Is the market open today?");
        await PostIdAsync(member.Client, "Road closed by the market.");

        var comment = await IdAsync(await member.Client.PostAsJsonAsync(
            $"/api/v1/community/posts/{others}/comments", new { body = "It reopens at noon." }, JsonOptions), "commentId");
        var reply = await IdAsync(await other.Client.PostAsJsonAsync(
            $"/api/v1/community/comments/{comment}/replies", new { body = "Thanks." }, JsonOptions), "commentId");

        (await member.Client.PostAsJsonAsync($"/api/v1/community/posts/{others}/reactions",
            new { reactionKey = "like" }, JsonOptions)).EnsureSuccessStatusCode();
        (await member.Client.PostAsJsonAsync("/api/v1/community/bookmarks",
            new { contentType = "post", contentId = others }, JsonOptions)).EnsureSuccessStatusCode();
        (await member.Client.PostAsJsonAsync($"/api/v1/community/follows/{other.Id}",
            new { targetType = "member" }, JsonOptions)).EnsureSuccessStatusCode();

        // Conversations: the other member asks, the member answers.
        var conversation = await IdAsync(await other.Client.PostAsJsonAsync("/api/v1/conversations", new
        {
            recipientId = member.Id,
            context = new
            {
                type = "MarketplaceListing",
                entityId = Guid.NewGuid().ToString("D"),
                entityTitle = "A bicycle",
                entitySubtitle = "Seller: Amara Okafor"
            }
        }, JsonOptions), "conversationId");

        (await other.Client.PostAsJsonAsync($"/api/v1/conversations/{conversation}/messages",
            new { text = "Still for sale?" }, JsonOptions)).EnsureSuccessStatusCode();
        (await member.Client.PostAsJsonAsync($"/api/v1/conversations/{conversation}/messages",
            new { text = "Yes." }, JsonOptions)).EnsureSuccessStatusCode();

        // Guides: a guide of theirs, published, and their vote on the other member's.
        await GuideAsync(member.Client, "Renewing a passport abroad");
        var othersGuide = await GuideAsync(other.Client, "Getting a residence permit");

        (await member.Client.PostAsJsonAsync($"/api/v1/guides/{othersGuide}/vote",
            new { kind = "Helpful" }, JsonOptions)).EnsureSuccessStatusCode();

        // Analytics records what they did as the outbox delivers it.
        await Factory.DrainOutboxAsync();

        return new Seeded(CommentId.From(reply), ConversationId.From(conversation));
    }

    private async Task<Member> MemberAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Member(auth.User.Id, client);
    }

    private static async Task<Guid> PostIdAsync(HttpClient client, string body) =>
        await IdAsync(await client.PostAsJsonAsync("/api/v1/community/posts",
            new { body, category = "Traffic", urgency = "Normal", publish = true }, JsonOptions), "postId");

    private static async Task<Guid> GuideAsync(HttpClient client, string title)
    {
        var id = await IdAsync(await client.PostAsJsonAsync("/api/v1/guides",
            new { title, categoryKey = "immigration", language = "en", countryCode = "NG" }, JsonOptions), "guideId");

        (await client.PutAsJsonAsync($"/api/v1/guides/{id}", new
        {
            title,
            countryCode = "NG",
            sections = new[]
            {
                new
                {
                    sectionId = Guid.NewGuid(),
                    title = "What to do",
                    order = 0,
                    blocks = new[] { new { blockId = Guid.NewGuid(), kind = "Markdown", order = 0, content = "Take the form." } }
                }
            }
        }, JsonOptions)).EnsureSuccessStatusCode();

        (await client.PostAsJsonAsync($"/api/v1/guides/{id}/publish", new { revisionNotes = "First edition." }, JsonOptions))
            .EnsureSuccessStatusCode();

        return id;
    }

    private static async Task<Guid> IdAsync(HttpResponseMessage response, string property)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").GetProperty(property).GetGuid();
    }
}
