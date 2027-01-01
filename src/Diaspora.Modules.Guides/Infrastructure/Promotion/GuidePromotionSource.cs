using Diaspora.Contracts.Financial.V1.Placements;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;

// The kernel's legacy identifier bag also declares a GuideId. The module-local identifier is the
// authoritative one for B8; the alias resolves the collision without renaming a domain concept.
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.Modules.Guides.Infrastructure.Promotion;

/// <summary>
/// A guide, as a promotion of it sees it (1 Jan 2027). Its author promotes it while it is published.
/// </summary>
public sealed class GuidePromotionSource : IPromotableSubjectSource
{
    private readonly IGuideReader _guides;

    public GuidePromotionSource(IGuideReader guides) => _guides = guides;

    public string SubjectType => PromotableSubjectTypes.Guide;

    public async Task<PromotableSubject?> DescribeAsync(
        Guid subjectId, Guid memberId, CancellationToken cancellationToken = default) =>
        await _guides.GetForReadAsync(GuideId.From(subjectId), cancellationToken) is { } guide
            ? new PromotableSubject(guide.AuthorId.Value == memberId, StandingOf(guide))
            : null;

    private static PromotableStanding StandingOf(Guide guide) =>
        guide.Status == GuideStatus.Archived ? PromotableStanding.Over
        : guide.IsDiscoverable ? PromotableStanding.Live
        : PromotableStanding.NotLive;
}
