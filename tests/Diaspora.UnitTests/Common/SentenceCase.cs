namespace Diaspora.UnitTests.Common;

/// <summary>
/// Title Case, found the way the app's own reader finds it (the app's
/// <c>src/lib/__tests__/support/sentence-case.ts</c>): a word after the first that starts with a
/// capital followed by a lower-case letter. The part of a hyphenated first word after its hyphen
/// counts too ("Step-Free"). Acronyms ("TV", "NGOs", "UAE") pass, and so do the proper names below.
/// </summary>
internal static class SentenceCase
{
    /// <summary>Words that keep their capitals wherever they stand, matched whole.</summary>
    private static readonly HashSet<string> ProperNames = new(StringComparer.Ordinal)
    {
        "Diaspora", // the product
        "African",  // "South African rand"
        "Wi-Fi",    // the trademark, an amenity
    };

    public static bool IsTitleCase(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return text
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select((word, index) => (Word: word, IsFirst: index == 0))
            .Where(item => !ProperNames.Contains(item.Word))
            .SelectMany(item => item.Word.Split('-').Skip(item.IsFirst ? 1 : 0))
            .Any(part => part.Length > 1 && char.IsUpper(part[0]) && char.IsLower(part[1]));
    }
}
