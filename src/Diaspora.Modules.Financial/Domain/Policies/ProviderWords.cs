namespace Diaspora.Modules.Financial.Domain.Policies;

/// <summary>
/// What a payment or payout provider said, kept to the length of the column it goes into (2 Jan 2027).
/// <para>
/// A provider writes as much as it likes, and one that lists every field it objects to writes a lot. A text the
/// database refuses fails the whole save, and with it what the answer was about: money that should have gone back to
/// somebody.
/// </para>
/// </summary>
public static class ProviderWords
{
    /// <summary>The start of it, whole words where it can, or null when nothing was said.</summary>
    public static string? Kept(string? words, int longest)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(longest);

        // PostgreSQL takes every character but this one.
        var said = words?.Replace("\0", string.Empty, StringComparison.Ordinal).Trim();

        if (string.IsNullOrEmpty(said))
        {
            return null;
        }

        if (said.Length <= longest)
        {
            return said;
        }

        // At the end of a word, so that no half of an address is left that nobody would know for one. A text without
        // spaces is cut where it is full, but never through a character that takes two places.
        var end = said.LastIndexOf(' ', longest);

        if (end < longest / 2)
        {
            end = char.IsHighSurrogate(said[longest - 1]) ? longest - 1 : longest;
        }

        return said[..end].TrimEnd();
    }
}
