using Diaspora.Modules.Recommendations.Domain.Enums;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An organization in this module's own words. In one place, because two contracts describe one: its publication, and
/// an edit.
/// </summary>
internal static class OrganizationCandidateMap
{
    /// <summary>
    /// What the interests of a member are compared with. The summary of <see cref="OrganizationPublishedConsumer"/>
    /// says why its languages are here.
    /// </summary>
    public static IReadOnlyList<(InterestKind Kind, string Key)> Attributes(
        string organizationTypeKey, IEnumerable<string> languages) =>
        [
            .. languages.Select(language => (InterestKind.Language, language)),
            (InterestKind.Tag, organizationTypeKey)
        ];
}
