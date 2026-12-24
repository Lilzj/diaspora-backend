using Microsoft.Data.Sqlite;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// An in-memory database behind one connection, which every test of a class and every loop of its host use at once.
/// It lives for as long as the connection is open.
/// </summary>
internal static class SharedInMemoryDatabase
{
    public static SqliteConnection Open()
    {
        var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();

        return connection;
    }

    /// <summary>
    /// Closes the connection, and the database with it.
    /// <para>
    /// <b>Closing it can throw when no test did anything wrong.</b> <see cref="SqliteConnection"/> keeps its commands in
    /// a list that nothing guards, and two users at the same moment can leave an empty slot in it. No later command
    /// looks that far. <c>Close</c> goes through all of it and throws a bare <see cref="NullReferenceException"/>, out of
    /// the fixture's cleanup: a red CI job on a run that says <c>Failed: 0</c>. The memory hangs off the database's own
    /// handle, so then that is closed instead.
    /// </para>
    /// </summary>
    public static void Close(SqliteConnection? connection)
    {
        if (connection is null)
        {
            return;
        }

        try
        {
            connection.Dispose();
        }
        catch (NullReferenceException)
        {
            connection.Handle?.Dispose();
        }
    }
}
