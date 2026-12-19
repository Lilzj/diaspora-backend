namespace Diaspora.Platform.Modules.Seeding;

/// <summary>
/// The one rule that lets a seeder bring a name it wrote into the house style without overwriting
/// staff.
/// <para>
/// <b>Seeding creates and never overwrites.</b> Staff rename catalogue rows in production, and a
/// seeder that wrote its own words back on every start would undo their work each release. The same
/// rule kept the Title Case names the catalogues were first seeded with ("Food &amp; Restaurants",
/// "Getting Started", "Cost of Living") after the owner chose sentence case for every title and label
/// a member reads (17 Dec 2026), so the app drew them beside its own words in sentence case.
/// </para>
/// <para>
/// <b>A name that differs from its seed's in letter case only is still the seed's own words.</b>
/// Nobody chose "Cost of Living" over "Cost of living" except the seed that wrote it, so a seeder
/// may give such a row the seed's capitals. A name staff changed to other words never matches and
/// stays theirs, which keeps "seeding never overwrites an operator" true. The financial catalogue's
/// move to US dollars (16 Dec 2026) reprices a row on the same terms: only while it still holds
/// exactly what was seeded.
/// </para>
/// </summary>
public static class SeededNames
{
    /// <summary>
    /// Whether <paramref name="held"/> is <paramref name="seeded"/> in other capitals, and nothing
    /// else. False when they are equal, when either is missing, and when any letter differs.
    /// </summary>
    public static bool DiffersOnlyInCase(string? held, string? seeded) =>
        held is not null
        && seeded is not null
        && !string.Equals(held, seeded, StringComparison.Ordinal)
        && string.Equals(held, seeded, StringComparison.OrdinalIgnoreCase);
}
