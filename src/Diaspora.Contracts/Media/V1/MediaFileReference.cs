using System.Diagnostics.CodeAnalysis;

namespace Diaspora.Contracts.Media.V1;

/// <summary>
/// How a module that keeps a file as text writes it down: <c>media:</c> and the identifier Media gave the upload
/// (23 Dec 2026).
/// <para>
/// A client may spell one identifier in several ways. Rows are written in one of them, so that everything which names
/// a file can be found by it.
/// </para>
/// </summary>
public static class MediaFileReference
{
    public const string Prefix = "media:";

    /// <summary>The spelling rows are written in.</summary>
    public static string To(Guid mediaId) => $"{Prefix}{mediaId:D}";

    /// <summary>
    /// The upload a reference names, with the prefix or as a bare identifier. Null for text that names none: a key in
    /// some other store, or the name a file had on somebody's phone.
    /// </summary>
    public static Guid? Read(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        var trimmed = reference.Trim();
        var candidate = trimmed.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[Prefix.Length..]
            : trimmed;

        return Guid.TryParse(candidate, out var mediaId) && mediaId != Guid.Empty ? mediaId : null;
    }

    /// <summary>The same reference in the spelling rows are written in. Text that names no upload stays as it is.</summary>
    [return: NotNullIfNotNull(nameof(reference))]
    public static string? Canonical(string? reference) => Read(reference) is { } mediaId ? To(mediaId) : reference;
}
