using System.Security.Cryptography;
using System.Text;
using Diaspora.Application.Identity.Legal;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity.Legal;

/// <summary>
/// The files that ship: the Terms and the Privacy Policy in every version (23 Dec 2026).
/// <para>
/// A member's record says "Terms of Service, 2026-10-07" and nothing about the words, so the words under that
/// version have to stay as they were. Nothing else on the platform would notice if they did not.
/// </para>
/// </summary>
public sealed class LegalTextFileTests
{
    /// <summary>
    /// The SHA-256 of every file. <b>To publish a new version, add a file and its line, which the failing test
    /// writes out. Never change or remove a line that is here:</b> members have agreed to that text, and a corrected
    /// comma is a new version.
    /// </summary>
    private static readonly Dictionary<string, string> Published = new(StringComparer.Ordinal)
    {
        ["privacy.2026-10-27"] = "1187c3c540efc793c79596b049ece09cfedb73036f1753b78c7b162405964706",
        ["terms.2026-10-07"] = "2606b2c93b2966950cb818e640adda527cead493928c451024cd7247cd2861f1",
    };

    [Fact]
    public void No_text_has_changed_since_it_was_published()
    {
        var shipped = Shipped();

        string[] problems =
        [
            .. shipped.Where(text => !Published.ContainsKey(text.Key))
                .Select(text => $"A new text. Add its line above: [\"{text.Key}\"] = \"{text.Value}\","),
            .. Published.Where(text => shipped.TryGetValue(text.Key, out var now) && now != text.Value)
                .Select(text => $"{text.Key} no longer says what members agreed to. Put the file back, and publish the change as a new version."),
            .. Published.Where(text => !shipped.ContainsKey(text.Key))
                .Select(text => $"{text.Key} is gone, and members agreed to it. Put the file back.")
        ];

        problems.Should().BeEmpty("a published text never changes and never goes away:\n" + string.Join("\n", problems));
    }

    [Fact]
    public void Every_file_can_be_read_and_says_which_text_it_is()
    {
        EmbeddedLegalTexts.Read().Select(text => $"{text.Document}.{text.Version}")
            .Should().BeEquivalentTo(Published.Keys);
    }

    /// <summary>
    /// No lawyer approved these two, the texts the app had until December 2026. An approved text is a new file with
    /// a date of its own. These stay what they are: whoever agreed to one agreed to a draft.
    /// </summary>
    [Fact]
    public void The_two_first_texts_are_drafts()
    {
        EmbeddedLegalTexts.Read()
            .Where(text => $"{text.Document}.{text.Version}" is "terms.2026-10-07" or "privacy.2026-10-27")
            .Should().HaveCount(2).And.OnlyContain(text => text.IsDraft);
    }

    // ── A file that is wrong ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("\"isDraft\": true,", "", "isDraft")]
    [InlineData("\"isDraft\"", "\"isDrfat\"", "isDrfat")]
    public void A_file_that_does_not_say_whether_it_is_a_draft_is_not_read(string words, string instead, string named)
    {
        var read = () => Read("terms.2026-12-23", Whole.Replace(words, instead, StringComparison.Ordinal));

        read.Should().Throw<System.Text.Json.JsonException>().WithMessage($"*{named}*");
    }

    [Theory]
    [InlineData("terms.2026-12-24", "says inside that it is terms 2026-12-23")]
    [InlineData("privacy.2026-12-23", "says inside that it is terms 2026-12-23")]
    public void A_file_under_another_name_is_not_read(string name, string problem)
    {
        var read = () => Read(name, Whole);

        read.Should().Throw<InvalidOperationException>().WithMessage($"*{problem}*");
    }

    [Theory]
    [InlineData("\"terms\"", "\"cookies\"", "is about 'cookies'")]
    [InlineData("\"2026-12-23\"", "\"23 December\"", "has the version '23 December', which is not a date")]
    [InlineData("\"An introduction.\"", "\" \"", "has something empty in it")]
    [InlineData("\"A paragraph.\"", "\"\"", "has something empty in it")]
    [InlineData("[\"A paragraph.\"]", "[]", "has something empty in it")]
    public void A_file_with_something_wrong_in_it_is_not_read(string words, string instead, string problem)
    {
        var read = () => Read("terms.2026-12-23", Whole.Replace(words, instead, StringComparison.Ordinal));

        read.Should().Throw<InvalidOperationException>().WithMessage($"*{problem}*");
    }

    [Fact]
    public void A_file_with_nothing_wrong_in_it_is_read()
    {
        var text = Read("terms.2026-12-23", Whole);

        text.AppliesFrom.Should().Be(new DateOnly(2026, 12, 23));
        text.Sections.Should().ContainSingle().Which.Paragraphs.Should().Equal("A paragraph.");
    }

    private const string Whole = """
        {
          "document": "terms",
          "title": "Terms of Service",
          "version": "2026-12-23",
          "isDraft": true,
          "mustBeAccepted": true,
          "introduction": "An introduction.",
          "sections": [{ "heading": "A heading", "paragraphs": ["A paragraph."] }]
        }
        """;

    private static LegalText Read(string name, string file) => EmbeddedLegalTexts.Read(
        $"{EmbeddedLegalTexts.Folder}{name}.json", new MemoryStream(Encoding.UTF8.GetBytes(file)));

    /// <summary>
    /// The hash of each file as Git keeps it. A checkout on Windows ends its lines with two characters where one
    /// on Linux uses one, and that is not a change to the text.
    /// </summary>
    private static SortedDictionary<string, string> Shipped()
    {
        var shipped = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var assembly = typeof(EmbeddedLegalTexts).Assembly;

        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(EmbeddedLegalTexts.Folder, StringComparison.Ordinal))
            {
                continue;
            }

            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!, Encoding.UTF8);
            var words = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);

            shipped[Path.GetFileNameWithoutExtension(name[EmbeddedLegalTexts.Folder.Length..])] =
                Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(words)));
        }

        return shipped;
    }
}
