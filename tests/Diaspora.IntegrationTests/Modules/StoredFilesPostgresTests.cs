using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The two sweeps that decide whether a stored file stays, on PostgreSQL (23 Dec 2026).
/// <para>
/// Each module says what its rows name through a query of its own, and SQLite may run one that PostgreSQL does not.
/// The upload sweep deletes nothing while a module cannot answer, so one such query would stop it for good, and only
/// the log would say so. Skipped unless <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class StoredFilesPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    public StoredFilesPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_both_sweeps_keep_what_a_row_names_and_delete_the_rest()
    {
        var owner = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var stored = await Factory.StoreOneOfEachAsync(owner);
        var forgotten = await owner.PictureAsync();
        Guid[] files = [.. stored.Keys];
        await Factory.ForgetClaimsAsync(files);

        // Old enough for both of them.
        await Factory.SweepAfterAsync(TimeSpan.FromDays(40), [.. files, forgotten]);
        await Factory.LetGoOfReviewFilesAsync();
        await Factory.SweepUploadsAsync();

        (await Factory.KeptAsync([.. files, forgotten])).Should().Equal(files);

        foreach (var (file, holder) in stored)
        {
            (await Factory.HolderAsync(file)).Should().Be(holder);
        }
    }
}
