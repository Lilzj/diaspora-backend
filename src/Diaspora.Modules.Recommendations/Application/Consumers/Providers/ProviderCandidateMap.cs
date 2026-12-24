using Diaspora.Modules.Recommendations.Domain.Enums;

namespace Diaspora.Modules.Recommendations.Application.Consumers.Providers;

/// <summary>
/// Providers' own words, translated into this module's. In one place, because a provider is described by three
/// contracts: its publication, an edit, and the status move that brings it back.
/// </summary>
internal static class ProviderCandidateMap
{
    /// <summary>
    /// 0–1. Below the middle: a publication says nothing that this module could vouch for, and reviews move it
    /// from there.
    /// </summary>
    public const decimal InitialQuality = 0.4m;

    /// <summary>
    /// The key when the publisher had one, the identifier when it did not. The summary of
    /// <see cref="ProviderPublishedConsumer"/> says why there is a fallback.
    /// </summary>
    public static string? CategoryKey(string? key, Guid? identifier) => key ?? identifier?.ToString();

    /// <summary>
    /// Conservative on anything unrecognised, and on a message that does not say: members-only rather than
    /// public. The summary of <see cref="ProviderPublishedConsumer"/> says why.
    /// </summary>
    public static CandidateVisibility Visibility(string? visibility) =>
        visibility?.Trim().ToLowerInvariant() switch
        {
            "public" => CandidateVisibility.Public,
            "verified" or "verifiedonly" => CandidateVisibility.Verified,
            "country" or "countryonly" => CandidateVisibility.CountryOnly,
            _ => CandidateVisibility.Members
        };
}
