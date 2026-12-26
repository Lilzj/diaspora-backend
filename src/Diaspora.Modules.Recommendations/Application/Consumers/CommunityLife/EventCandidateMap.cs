using Diaspora.Modules.Recommendations.Domain.Enums;

namespace Diaspora.Modules.Recommendations.Application.Consumers.CommunityLife;

/// <summary>
/// An event in this module's own words. In one place, because two contracts describe one: its publication, and an edit.
/// </summary>
internal static class EventCandidateMap
{
    /// <summary>
    /// What the interests of a member are compared with. The summary of <see cref="EventPublishedConsumer"/> says why
    /// "free" and the like are tags.
    /// </summary>
    public static IReadOnlyList<(InterestKind Kind, string Key)> Attributes(
        IEnumerable<string> facets,
        string attendanceMode,
        bool isFree,
        bool isFamilyFriendly,
        bool isChildFriendly,
        bool isStudentFocused)
    {
        List<string> tags = [.. facets, attendanceMode];

        if (isFree) tags.Add("free");
        if (isFamilyFriendly) tags.Add("family-friendly");
        if (isChildFriendly) tags.Add("child-friendly");
        if (isStudentFocused) tags.Add("student-focused");

        return [.. tags.Select(tag => (InterestKind.Tag, tag))];
    }
}
