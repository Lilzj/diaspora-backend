using System.Net;
using System.Net.Http.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The name a reviewer holds beside somebody's papers (24 Dec 2026).
/// <para>
/// A check is about the name it was sent under, and an approval speaks for that one. A member can change what they are
/// called at any time, so the check keeps it.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class NameOnACheckTests : TrustOutcomeTestBase
{
    private const string NewName = "Amara Diallo";

    public NameOnACheckTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_reviewer_is_shown_the_name_the_papers_were_sent_under()
    {
        var person = await MemberAsync();
        var check = await AskAboutThemselvesAsync(person);

        var before = await ReadSheetAsync(await ReviewerAsync(), check);
        before.MemberName.Should().Be(OwnName);
        before.MemberNameNow.Should().BeNull("they are still called that");

        await TakeTheNameAsync(person, NewName);

        var after = await ReadSheetAsync(await ReviewerAsync(), check);
        after.MemberName.Should().Be(OwnName);
        after.MemberNameNow.Should().Be(NewName);

        var own = await ReadSheetAsync(person, check);
        own.MemberName.Should().BeNull("only a reviewer is told who somebody is");
        own.MemberNameNow.Should().BeNull();
    }

    /// <summary>A name that does not match the passport is one of the things a reviewer asks about.</summary>
    [Fact]
    public async Task Somebody_who_answers_their_reviewer_is_checked_under_the_name_they_have_by_then()
    {
        var person = await MemberAsync();
        var check = await AskAboutThemselvesAsync(person);
        await DecideAsync(check, AskForMore);
        await TakeTheNameAsync(person, NewName);

        (await AskAboutThemselvesAsync(person)).Should().Be(check, "it is the same check");

        var sheet = await ReadSheetAsync(await ReviewerAsync(), check);
        sheet.MemberName.Should().Be(NewName);
        sheet.MemberNameNow.Should().BeNull();
    }

    /// <summary>A check on a name is asked for on the page that shows it, which says whose name it is.</summary>
    [Fact]
    public async Task Nobody_asks_about_a_name_without_a_page()
    {
        var person = await MemberAsync();

        var refused = await person.Client.PostAsJsonAsync(Verifications, new { type = "PageName" }, JsonOptions);

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Ask for this check on the page");
    }
}
