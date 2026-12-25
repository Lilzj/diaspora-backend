using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Policies;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.CommentThreadTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The deepest thread there can be, on PostgreSQL (24 Dec 2026). A comment keeps the ids of everything it is beneath, and
/// PostgreSQL refuses what is longer than its column, where SQLite takes anything. What else a thread holds is in
/// <see cref="CommentAnswersTests"/>. Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable
/// database.
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class CommentAnswersPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public CommentAnswersPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_the_deepest_answer_there_can_be_is_in_the_thread()
    {
        var writer = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var post = await writer.PublishPostAsync("Is the market open on Friday?");
        var chain = await ChainUnderAsync(writer.Client, post, CommunityLimits.MaxCommentDepth);

        (await ThreadUnderAsync(writer.Client, post)).Should().HaveCount(chain.Count);
    }
}
