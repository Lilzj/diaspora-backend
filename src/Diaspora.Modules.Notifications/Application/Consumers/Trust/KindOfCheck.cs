using System.Text.RegularExpressions;

namespace Diaspora.Modules.Notifications.Application.Consumers.Trust;

/// <summary>
/// A kind of check, as a sentence names it (24 Dec 2026). Trust sends its own name for it, such as "HousingListing",
/// and one that it adds later becomes words in the same way.
/// </summary>
internal static partial class KindOfCheck
{
    public static string InWords(string kind) => kind switch
    {
        "Diaspora" => kind,

        // What the app's Trust Centre calls it.
        "Country" => "country residency",
        "Organization" => "organisation",
        _ => Capital().Replace(kind, " $0").TrimStart().ToLowerInvariant()
    };

    [GeneratedRegex("[A-Z]")]
    private static partial Regex Capital();
}
