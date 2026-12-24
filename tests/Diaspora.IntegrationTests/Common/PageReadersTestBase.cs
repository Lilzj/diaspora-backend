using System.Linq.Expressions;
using System.Net;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// What the tests of who reads a page share: people to ask as, which of them gets an address, and what staff decide
/// about a row.
/// </summary>
public abstract class PageReadersTestBase : PooledIdentityTestBase
{
    protected const string Media = "/api/v1/media";

    protected PageReadersTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Somebody a test asks as. The name is what the test then says about them.</summary>
    protected sealed record Reader(string Name, HttpClient Client);

    protected static async Task<List<string>> GotByAsync(IEnumerable<Reader> readers, string path)
    {
        ArgumentNullException.ThrowIfNull(readers);

        var got = new List<string>();

        foreach (var reader in readers)
        {
            var answer = await reader.Client.GetAsync(path);

            // A refusal and not a failure: a page that breaks would pass for one that is closed.
            answer.StatusCode.Should().BeOneOf(
                [HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.NotFound],
                "{0} asked for {1}",
                reader.Name,
                path);

            if (answer.StatusCode == HttpStatusCode.OK)
            {
                got.Add(reader.Name);
            }
        }

        return got;
    }

    protected static IEnumerable<string> NamesOf(IEnumerable<Reader> readers) => readers.Select(reader => reader.Name);

    // ── People, and what staff decide ────────────────────────────────────────────────────────

    protected async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>The readers with nothing to do with a page: a member, a moderator, and a request without a token.</summary>
    protected async Task<Reader[]> OthersAsync()
    {
        var stranger = await PersonAsync();
        var (_, staff) = await SignInAsRoleAsync("Moderator");

        return
        [
            new("a stranger", stranger.Client),
            new("staff", Factory.Person(staff).Client),
            new("no token", Factory.CreateClient())
        ];
    }

    /// <summary>
    /// What a decision on a moderation case does to a row, and a shop's closing, which only the deletion of its
    /// owner's account does. How a case is decided is each module's own test.
    /// </summary>
    protected Task ChangeAsync<TRow>(Expression<Func<TRow, bool>> which, Action<TRow> change)
        where TRow : class
    {
        ArgumentNullException.ThrowIfNull(change);

        return Factory.ChangeAsync(async db => change(await db.Set<TRow>().AsSplitQuery().SingleAsync(which)));
    }
}
