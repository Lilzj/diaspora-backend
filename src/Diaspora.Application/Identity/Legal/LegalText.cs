using System.Globalization;
using Diaspora.Domain.Identity.Agreements;

namespace Diaspora.Application.Identity.Legal;

/// <summary>
/// One version of the Terms or of the Privacy Policy, word for word as a member reads it. Each is a file beside
/// this one, for example <c>terms/2026-10-07.json</c>.
/// <para>
/// <b>A file is never changed once it has been published, not even by a comma.</b> A member's record names a
/// version, so the version has to go on saying what they read. A correction is a new file.
/// <c>LegalTextFileTests</c> holds the hash of every one.
/// </para>
/// </summary>
public sealed record LegalText
{
    /// <summary>How a version is written: the date it applies from.</summary>
    public const string VersionFormat = "yyyy-MM-dd";

    /// <summary>One of <see cref="MemberAgreement.Documents"/>.</summary>
    public required string Document { get; init; }

    public required string Title { get; init; }

    /// <summary>The date it applies from, as in 2026-12-23. Also the name of its file.</summary>
    public required string Version { get; init; }

    /// <summary>Not approved yet. A draft is shown while there is nothing better, says so, and asks nobody.</summary>
    public required bool IsDraft { get; init; }

    /// <summary>
    /// Whether members who agreed to an earlier version are asked again. A corrected spelling does not ask ten
    /// thousand people. A draft carries what the real text will say, so that approving it cannot forget to ask.
    /// </summary>
    public required bool MustBeAccepted { get; init; }

    public required string Introduction { get; init; }

    public required IReadOnlyList<LegalTextSection> Sections { get; init; }

    public DateOnly AppliesFrom => DateOnly.ParseExact(Version, VersionFormat, CultureInfo.InvariantCulture);
}

/// <summary>A heading and what is under it. A paragraph that starts with a bullet is one line of a list.</summary>
public sealed record LegalTextSection
{
    public required string Heading { get; init; }

    public required IReadOnlyList<string> Paragraphs { get; init; }
}
