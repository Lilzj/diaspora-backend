using System.Net;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Notifications.Catalog.Rules;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.CommentThreadTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// PostgreSQL ends a connection while somebody's words are being saved, as it does when it restarts (26 Dec 2026). The
/// strategy is the deployment's, and so is what the driver makes of it. The cases one by one are in the unit tests, on
/// SQLite (<c>LostConnectionTests</c>). Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable
/// database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class LostConnectionPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Community = "/api/v1/community";

    public LostConnectionPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    /// <summary>The reaction was there after the second try, and nobody heard of it.</summary>
    [PostgresFact]
    public async Task On_postgres_whoever_wrote_a_post_hears_of_a_reaction_whose_connection_was_lost()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var reader = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        Factory.Connections.EndBefore("INSERT INTO community.reactions");

        (await reader.PostAsync($"{Community}/posts/{post}/reactions", new { reactionKey = "like" }))
            .EnsureSuccessStatusCode();
        await Factory.DrainOutboxAsync();

        Factory.Connections.Ended.Should().Be(1);
        (await Factory.NoticesAsync(writer.Id)).Select(notice => notice.TemplateKey)
            .Should().ContainSingle(key => key == NotificationTemplateKeys.CommunityReaction);
    }

    /// <summary>The comment was there twice, and the post counted both.</summary>
    [PostgresFact]
    public async Task On_postgres_a_comment_whose_connection_was_lost_is_not_there_until_it_is_sent_again()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        Factory.Connections.EndBefore("INSERT INTO community.comments");

        var refused = await SendAsync();

        Factory.Connections.Ended.Should().Be(1);
        (Answer: refused.StatusCode, Comments: (await ThreadUnderAsync(writer.Client, post)).Count)
            .Should().Be((HttpStatusCode.ServiceUnavailable, 0));
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Nothing was changed; please try again.");

        (await SendAsync()).EnsureSuccessStatusCode();

        (await ThreadUnderAsync(writer.Client, post)).Should().Equal("Until six.");

        Task<HttpResponseMessage> SendAsync() =>
            writer.PostAsync($"{Community}/posts/{post}/comments", new { body = "Until six." });
    }

    /// <summary>
    /// Beginning a transaction sends nothing to PostgreSQL, so a connection that is gone is found by the first statement
    /// in it. That is the receipt's, and the comment is written over the next connection.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_comment_over_a_connection_that_was_gone_already_is_written_once()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        Factory.Connections.EndAtTheTransactionOf($"{post}/comments");

        (await writer.PostAsync($"{Community}/posts/{post}/comments", new { body = "Until six." }))
            .EnsureSuccessStatusCode();

        Factory.Connections.Ended.Should().Be(1);
        (await ThreadUnderAsync(writer.Client, post)).Should().Equal("Until six.");
    }
}
