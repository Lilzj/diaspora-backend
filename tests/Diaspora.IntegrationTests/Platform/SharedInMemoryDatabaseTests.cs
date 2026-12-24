using System.Collections;
using System.Reflection;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Diaspora.IntegrationTests.Platform;

/// <summary>
/// The suite's own database, and not the platform's: a red run has to mean that a test failed
/// (<see cref="SharedInMemoryDatabase.Close"/>).
/// </summary>
public sealed class SharedInMemoryDatabaseTests
{
    [Fact]
    public void It_closes_even_after_two_users_left_an_empty_slot_among_its_commands()
    {
        var connection = SharedInMemoryDatabase.Open();
        var database = connection.Handle!;

        // What two threads leave behind now and then, put there on purpose.
        CommandsOf(connection).Add(null);

        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT 1";
            command.ExecuteScalar().Should().Be(1L, "nobody who uses it afterwards notices");
        }

        SharedInMemoryDatabase.Close(connection);

        database.IsClosed.Should().BeTrue("its memory is given back all the same");
    }

    private static IList CommandsOf(SqliteConnection connection) =>
        (IList)typeof(SqliteConnection)
            .GetField("_commands", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(connection)!;
}
