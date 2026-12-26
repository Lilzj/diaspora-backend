using System.Globalization;

namespace Diaspora.Modules.Automation.Application.Engine;

/// <summary>
/// Whether two lists of areas have one in common.
/// <para>
/// An area goes by its id in the Location module or by a name, and people type names in their own way:
/// "flic-en-flac" is Flic en Flac, and "la residence" is La Résidence.
/// </para>
/// </summary>
internal static class AreaNames
{
    private const CompareOptions AsPeopleTypeThem =
        CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace | CompareOptions.IgnoreSymbols;

    /// <summary>One value for everything a place is called. Null when nothing is known of it.</summary>
    public static string? List(Guid? areaId, params string?[] names)
    {
        var known = names
            .Prepend(areaId?.ToString("D"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToArray();

        return known.Length == 0 ? null : string.Join(',', known);
    }

    public static bool HaveOneInCommon(string? left, string? right)
    {
        var others = Split(right);

        return Split(left).Any(area => others.Any(other => AreSame(area, other)));
    }

    private static bool AreSame(string left, string right) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(left, right, AsPeopleTypeThem) == 0;

    private static string[] Split(string? value) =>
        value?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
}
