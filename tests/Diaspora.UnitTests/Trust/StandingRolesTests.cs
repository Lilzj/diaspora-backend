using System.Text.RegularExpressions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Trust;

/// <summary>
/// The roles a country standing displays, and the script that moved the stored ones (19 Dec 2026).
/// <para>
/// <see cref="CountryStanding.Role"/> is stored, so the words in C# and the words
/// <c>docs/migrations/2026-12-19-standing-roles-in-sentence-case.sql</c> writes are two copies of
/// one fact. A typo in the script would leave rows reading words no standing writes.
/// </para>
/// </summary>
public sealed partial class StandingRolesTests
{
    private const string Script = "docs/migrations/2026-12-19-standing-roles-in-sentence-case.sql";

    [Fact]
    public void Every_role_is_written_in_sentence_case() =>
        StandingRoles.All.Should().NotContain(role => SentenceCase.IsTitleCase(role));

    [Fact]
    public void The_script_moves_each_old_role_to_one_a_standing_writes_and_changes_only_its_capitals()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot().FullName, Script));
        var moves = Move().Matches(text).Select(match => (From: match.Groups["from"].Value, To: match.Groups["to"].Value)).ToList();

        moves.Select(move => move.To).Should().BeEquivalentTo(StandingRoles.All);
        moves.Should().OnlyContain(
            move => string.Equals(move.From, move.To, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(move.From, move.To, StringComparison.Ordinal),
            "the script recases a role and changes nothing else about it");

        var filter = text[text.LastIndexOf("WHERE", StringComparison.Ordinal)..];
        Quoted().Matches(filter).Select(match => match.Groups["text"].Value)
            .Should().BeEquivalentTo(moves.Select(move => move.From), "the script updates only the rows it moves");
    }

    [GeneratedRegex(@"WHEN '(?<from>[^']+)'\s+THEN '(?<to>[^']+)'")]
    private static partial Regex Move();

    [GeneratedRegex(@"'(?<text>[^']+)'")]
    private static partial Regex Quoted();

    private static DirectoryInfo RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (directory.GetFiles("Diaspora.slnx").Length > 0)
            {
                return directory;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not find Diaspora.slnx above " + AppContext.BaseDirectory + ".");
    }
}
