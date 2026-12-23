using Diaspora.Domain.Identity.Agreements;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Application.Identity.Legal;

/// <inheritdoc cref="ILegalTexts" />
public sealed class LegalTexts : ILegalTexts
{
    /// <summary>Every version of each document, the newest first.</summary>
    private readonly ILookup<string, LegalText> _versions;
    private readonly IClock _clock;

    public LegalTexts(IEnumerable<LegalText> texts, IClock clock)
    {
        ArgumentNullException.ThrowIfNull(texts);
        ArgumentNullException.ThrowIfNull(clock);

        _versions = texts
            .OrderByDescending(text => text.AppliesFrom)
            .ToLookup(text => text.Document, StringComparer.Ordinal);
        _clock = clock;
    }

    public IReadOnlyList<LegalText> Current() =>
        [.. MemberAgreement.Documents.All.Select(CurrentOf).OfType<LegalText>()];

    public LegalText? Find(string document, string version) =>
        _versions[document].FirstOrDefault(text => string.Equals(text.Version, version, StringComparison.Ordinal));

    public IReadOnlyList<LegalText> WaitingFor(IReadOnlyCollection<MemberAgreement> agreed)
    {
        ArgumentNullException.ThrowIfNull(agreed);

        return [.. MemberAgreement.Documents.All
            .Where(document => StillAsks(document, agreed))
            .Select(CurrentOf)
            .OfType<LegalText>()];
    }

    /// <summary>
    /// The newest approved text whose day has come. A draft is current only while no text is approved, so one that
    /// is being written cannot take the place of the text that applies.
    /// </summary>
    private LegalText? CurrentOf(string document) =>
        InForce(document).FirstOrDefault(text => !text.IsDraft) ?? InForce(document).FirstOrDefault();

    /// <summary>
    /// The last version that asked everybody decides whether a member is asked; what they are then shown is the
    /// current one. Asking about the current version alone would let a corrected spelling, which asks nobody, end
    /// the question for everybody who had not answered it yet.
    /// </summary>
    private bool StillAsks(string document, IReadOnlyCollection<MemberAgreement> agreed)
    {
        var asked = InForce(document).FirstOrDefault(text => text is { IsDraft: false, MustBeAccepted: true });

        return asked is not null && !agreed.Any(record =>
            string.Equals(record.Document, document, StringComparison.Ordinal)
            && Find(document, record.Version) is { IsDraft: false } read
            && read.AppliesFrom >= asked.AppliesFrom);
    }

    private IEnumerable<LegalText> InForce(string document)
    {
        var today = DateOnly.FromDateTime(_clock.UtcNow.UtcDateTime);

        return _versions[document].Where(text => text.AppliesFrom <= today);
    }
}
