using System.Net;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging.Outbox.Abstractions;
using Diaspora.Platform.Messaging.Outbox.Model;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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

    protected override void Dispose(bool disposing)
    {
        Factory.Connections.EndNothing();

        base.Dispose(disposing);
    }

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
        (await refused.Content.ReadAsStringAsync()).Should().Contain("nothing was saved. Please try again.");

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

    // ── When it goes on as if nothing had happened ───────────────────────

    /// <summary>
    /// Whom the reader follows is asked before the comment is written, and a failure there only narrows the answer. The
    /// next statement opened another connection, without the transaction: the comment was saved, the request failed, and
    /// whoever sent it again had written it twice.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_comment_is_not_saved_when_a_question_before_it_lost_the_connection()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        Factory.Connections.EndBefore("FROM community.follows");

        var refused = await SendAsync();

        Factory.Connections.Ended.Should().Be(1);
        (Answer: refused.StatusCode, Comments: (await ThreadUnderAsync(writer.Client, post)).Count)
            .Should().Be((HttpStatusCode.ServiceUnavailable, 0));

        (await SendAsync()).EnsureSuccessStatusCode();

        (await ThreadUnderAsync(writer.Client, post)).Should().Equal("Until six.");

        Task<HttpResponseMessage> SendAsync() =>
            writer.PostAsync($"{Community}/posts/{post}/comments", new { body = "Until six." });
    }

    /// <summary>
    /// The row was written, and the connection went before anything else was said over it. EF writes that to its log and
    /// calls the save a success, so what comes next is the message about it.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_nobody_hears_of_a_reaction_that_went_with_its_connection()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var reader = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");

        Factory.Connections.EndAfterSaving("INSERT INTO community.reactions");

        var refused = await ReactAsync();

        await Factory.DrainOutboxAsync();

        Factory.Connections.Ended.Should().Be(1);
        (Answer: refused.StatusCode, Notices: await CountNoticesAsync())
            .Should().Be((HttpStatusCode.ServiceUnavailable, 0));

        (await ReactAsync()).EnsureSuccessStatusCode();
        await Factory.DrainOutboxAsync();

        (await CountNoticesAsync()).Should().Be(1);

        Task<HttpResponseMessage> ReactAsync() =>
            reader.PostAsync($"{Community}/posts/{post}/reactions", new { reactionKey = "like" });

        async Task<int> CountNoticesAsync() => (await Factory.NoticesAsync(writer.Id))
            .Count(notice => notice.TemplateKey == NotificationTemplateKeys.CommunityReaction);
    }

    /// <summary>
    /// A message that is given up is taken out of the outbox, and a letter about it is kept. The letter goes with the
    /// connection, and the statement that takes the message out names its transaction before it asks for another one: it
    /// is the driver that says no.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_message_that_is_given_up_is_never_lost()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        await Factory.DrainOutboxAsync();
        await writer.PublishPostAsync("Is the market open on Friday?");

        using var scope = Factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var message = await context.Set<OutboxMessage>().AsNoTracking().OrderBy(waiting => waiting.Sequence).FirstAsync();

        Factory.Connections.EndAfterSaving("outbox_dead_letters");

        var refusal = await Record.ExceptionAsync(() => store.DeadLetterAsync(
            message.Sequence, OutboxDeadLetterReason.MaxAttemptsExceeded, "gave up", DateTimeOffset.UtcNow));

        Factory.Connections.Ended.Should().Be(1);
        refusal.Should().BeOfType<TransientTransactionFailureException>();
        (Messages: await context.Set<OutboxMessage>().CountAsync(waiting => waiting.MessageId == message.MessageId),
                Letters: await context.Set<OutboxDeadLetter>().CountAsync(letter => letter.MessageId == message.MessageId))
            .Should().Be((1, 0));
    }

    /// <summary>
    /// The connection is there this time, and the transaction is over all the same. PostgreSQL ends one at the first
    /// statement that fails, answers its commit with a rollback, and the driver does not say so.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_work_that_keeps_a_failed_question_to_itself_is_not_reported_as_saved()
    {
        var said = await Factory.OnTheDatabaseAsync(KeepAFailedQuestionToItselfAsync);

        said.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.InFailedSqlTransaction);
    }

    /// <summary>Nor work that other work begins in a scope of its own. That one goes the way without retries.</summary>
    [PostgresFact]
    public async Task On_postgres_work_inside_other_work_is_not_reported_as_saved_either()
    {
        var said = await Factory.OnTheDatabaseAsync(outer => outer.ExecuteTransactionalAsync(
            _ => Factory.OnTheDatabaseAsync(KeepAFailedQuestionToItselfAsync)));

        said.Should().BeOfType<PostgresException>()
            .Which.SqlState.Should().Be(PostgresErrorCodes.InFailedSqlTransaction);
    }

    private static Task<Exception?> KeepAFailedQuestionToItselfAsync(DiasporaDbContext context) =>
        Record.ExceptionAsync(() => context.ExecuteTransactionalAsync(async token =>
        {
            await Record.ExceptionAsync(() => context.Database.ExecuteSqlAsync($"SELECT 1 / 0", token));

            return 0;
        }));

    /// <summary>
    /// All three were due when the pass began. While the first one goes out, its author calls the second off and gives
    /// the third another day.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_guide_that_is_called_off_while_another_goes_out_stays_a_draft()
    {
        var author = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var first = await Factory.DueGuideAsync(author, "Opening a bank account", minutesAgo: 10);
        var second = await Factory.DueGuideAsync(author, "Registering with a doctor", minutesAgo: 5);
        var third = await Factory.DueGuideAsync(author, "Finding a school", minutesAgo: 3);

        Factory.Connections.LetHappenBefore("INSERT INTO platform.outbox_messages", async () =>
        {
            (await author.Client.DeleteAsync($"/api/v1/guides/{second.Value}/schedule")).EnsureSuccessStatusCode();
            await author.SendAsync(
                $"/api/v1/guides/{third.Value}/schedule", new { publishAt = DateTimeOffset.UtcNow.AddDays(1) });
        });
        await Factory.PublishDueGuidesAsync();

        (await Factory.GuideStatusAsync(first), await Factory.GuideStatusAsync(second), await Factory.GuideStatusAsync(third))
            .Should().Be((GuideStatus.Published, GuideStatus.Draft, GuideStatus.Draft));
    }

    /// <summary>
    /// Two guides are due, and the connection goes when the first one is about to be announced. Its announcement was
    /// saved with the second guide, and it was announced again when it really went out.
    /// </summary>
    [PostgresFact]
    public async Task On_postgres_a_guide_is_announced_once_and_not_before_it_is_published()
    {
        var author = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var first = await Factory.DueGuideAsync(author, "Opening a bank account", minutesAgo: 10);
        var second = await Factory.DueGuideAsync(author, "Registering with a doctor", minutesAgo: 5);

        Factory.Connections.EndBefore("INSERT INTO platform.outbox_messages");
        await Factory.PublishDueGuidesAsync();

        Factory.Connections.Ended.Should().Be(1);
        (await EverythingAsync()).Should().Be((GuideStatus.Draft, 0, GuideStatus.Published, 1));

        await Factory.PublishDueGuidesAsync();

        (await EverythingAsync()).Should().Be((GuideStatus.Published, 1, GuideStatus.Published, 1));

        async Task<(GuideStatus First, int ItsNews, GuideStatus Second, int ItsNewsToo)> EverythingAsync() =>
            (await Factory.GuideStatusAsync(first), await CountNewsAsync(first.Value),
                await Factory.GuideStatusAsync(second), await CountNewsAsync(second.Value));

        Task<int> CountNewsAsync(Guid guide) => Factory.OnTheDatabaseAsync(async context =>
            (await context.Set<OutboxMessage>().AsNoTracking()
                .Where(message => message.EventType.Contains("GuidePublished"))
                .ToListAsync())
            .Count(message => message.Payload.Contains(guide.ToString(), StringComparison.Ordinal)));
    }
}
