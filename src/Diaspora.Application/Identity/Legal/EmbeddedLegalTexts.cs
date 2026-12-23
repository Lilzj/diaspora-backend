using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Diaspora.Domain.Identity.Agreements;

namespace Diaspora.Application.Identity.Legal;

/// <summary>
/// Reads the texts that ship inside this assembly. A file that is wrong stops the reading rather than being
/// skipped: a version nobody can open would leave members' records pointing at nothing.
/// </summary>
public static class EmbeddedLegalTexts
{
    /// <summary>What the name of every text starts with; the document, the version and <c>.json</c> follow.</summary>
    public const string Folder = "Diaspora.Application.Identity.Legal.";

    private const string Extension = ".json";

    /// <summary>A name that means nothing is a spelling mistake, such as a draft that forgot to say it is one.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static IReadOnlyList<LegalText> Read()
    {
        var assembly = typeof(EmbeddedLegalTexts).Assembly;

        return [.. assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(Folder, StringComparison.Ordinal)
                && name.EndsWith(Extension, StringComparison.Ordinal))
            .Select(name =>
            {
                using var file = assembly.GetManifestResourceStream(name)!;

                return Read(name, file);
            })];
    }

    public static LegalText Read(string name, Stream file)
    {
        var text = JsonSerializer.Deserialize<LegalText>(file, Json)
            ?? throw new InvalidOperationException($"The legal text '{name}' is empty.");

        return Problem(name, text) is { } problem
            ? throw new InvalidOperationException($"The legal text '{name}' {problem}.")
            : text;
    }

    private static string? Problem(string name, LegalText text)
    {
        if (!MemberAgreement.Documents.All.Contains(text.Document))
        {
            return $"is about '{text.Document}', which members are not asked to agree to";
        }

        if (!DateOnly.TryParseExact(
                text.Version, LegalText.VersionFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return $"has the version '{text.Version}', which is not a date";
        }

        if (name != $"{Folder}{text.Document}.{text.Version}{Extension}")
        {
            return $"says inside that it is {text.Document} {text.Version}";
        }

        var words = text.Sections
            .SelectMany(section => section.Paragraphs.Prepend(section.Heading))
            .Prepend(text.Introduction)
            .Prepend(text.Title);

        return text.Sections.Count == 0
            || text.Sections.Any(section => section.Paragraphs.Count == 0)
            || words.Any(string.IsNullOrWhiteSpace)
                ? "has something empty in it"
                : null;
    }
}
