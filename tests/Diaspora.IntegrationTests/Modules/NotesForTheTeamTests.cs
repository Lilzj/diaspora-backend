using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// What a reviewer writes for the team is read by staff, and what they write for the person is read by the person —
/// 24 Dec 2026.
/// <para>
/// The review form asks for the two apart. The record keeps both, and who is asking is looked at when an answer is
/// written, so a check that was decided long ago is answered like one decided today.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class NotesForTheTeamTests : TrustOutcomeTestBase
{
    private const string Note = "Rang the landlord, who remembers them well.";
    private const string ForThePerson = "The register no longer lists the address.";
    private const string CopyOfTheirData = "the copy of their data";

    public NotesForTheTeamTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Theory]
    [InlineData("Approve", "Approved")]
    [InlineData("PartiallyApprove", "PartiallyApproved")]
    [InlineData("Escalate", "UnderInvestigation")]
    public async Task A_note_for_the_team_is_read_by_staff_and_not_by_the_person(string decision, string status)
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");

        await DecideAsync(check, new { decision, notes = Note, details = StillNeeded });

        (await WhereItIsReadAsync(person, check, Note)).Should().BeEmpty();
        (await (await ReviewerAsync()).Client.GetStringAsync($"{Verifications}/{check}")).Should().Contain(Note);

        // The person has the answer, so it is only the note that they do not have.
        (await ReadCheckAsync(person, check)).Verification.Status.Should().Be(status);
    }

    /// <summary>
    /// The same search finds what was written for the person in every place, so where it finds no note there is none.
    /// </summary>
    [Fact]
    public async Task What_a_reviewer_writes_for_the_person_is_read_wherever_they_are_told_about_it()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");

        await DecideAsync(check, new { decision = "Approve", notes = Note });
        await DecideAsync(check, new { decision = "Revoke", details = ForThePerson });

        (await WhereItIsReadAsync(person, check, ForThePerson)).Should().Equal([.. PagesAbout(check), CopyOfTheirData]);
        (await WhereItIsReadAsync(person, check, Note)).Should().BeEmpty();
    }

    /// <summary>The app knows the field, so it stays in the answer with nothing in it.</summary>
    [Fact]
    public async Task The_comment_on_a_document_is_for_staff_and_the_person_finds_the_field_empty()
    {
        var person = await NewcomerAsync();
        var check = await AskAboutACountryAsync(person, "MU");

        await DecideAsync(check, new { decision = "Approve", notes = Note });

        (await CheckAsync(check)).Documents.Should().ContainSingle()
            .Which.ReviewComment.Should().Be(Note, "the record keeps it for the next reviewer");
        (await CommentsAsync(await ReviewerAsync(), check)).Should().Equal(Note);
        (await CommentsAsync(person, check)).Should().Equal([null]);
    }

    /// <summary>Nobody decides their own check, so for that one they are the person and not the team.</summary>
    [Fact]
    public async Task Somebody_on_the_team_reads_their_own_check_as_anybody_else_reads_theirs()
    {
        var colleague = await StaffAsync();
        var check = await AskAboutACountryAsync(colleague, "MU");

        await DecideAsync(check, new { decision = "Approve", notes = Note });

        (await WhereItIsReadAsync(colleague, check, Note)).Should().BeEmpty();
        (await ReadCheckAsync(colleague, check)).Reviews[^1].DecidedBy.Should().Be("Compliance team");
    }

    /// <summary>The check, the list, the journey and the inbox.</summary>
    private static string[] PagesAbout(Guid check) =>
        [$"{Verifications}/{check}", Verifications, "/api/v1/trust/timeline", "/api/v1/notifications?take=50"];

    /// <summary>The places where somebody finds these words, of all that tell a person about their own checks.</summary>
    private async Task<IReadOnlyList<string>> WhereItIsReadAsync(Person person, Guid check, string words)
    {
        var found = new List<string>();

        foreach (var page in PagesAbout(check))
        {
            if ((await person.Client.GetStringAsync(page)).Contains(words, StringComparison.Ordinal))
            {
                found.Add(page);
            }
        }

        if ((await Factory.ExportModuleAsync("Trust", person.Id)).AllValues()
            .Any(value => value.Contains(words, StringComparison.Ordinal)))
        {
            found.Add(CopyOfTheirData);
        }

        return found;
    }

    private static async Task<IReadOnlyList<string?>> CommentsAsync(Person reader, Guid check)
    {
        using var answer = JsonDocument.Parse(await reader.Client.GetStringAsync($"{Verifications}/{check}"));

        return
        [
            .. answer.RootElement.GetProperty("data").GetProperty("documents").EnumerateArray()
                .Select(document => document.GetProperty("reviewComment").GetString())
        ];
    }
}
