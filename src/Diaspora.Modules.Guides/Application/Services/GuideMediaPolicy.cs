using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.Guides.Application.Services;

/// <summary>
/// Whoever may read a guide sees its pictures: those at its head and those in its text.
/// <para>
/// It is the guide as it stands now. A picture that only an earlier version showed is its author's again.
/// </para>
/// </summary>
public sealed class GuideMediaPolicy : PageMediaPolicy
{
    private readonly IGuideReader _guides;
    private readonly GuideAuthorizationService _authorization;

    public GuideMediaPolicy(IGuideReader guides, GuideAuthorizationService authorization)
    {
        _guides = guides;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.Guide;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var guide = await _guides.GetForReadAsync(GuideId.From(request.OwnerId), cancellationToken);

        return guide is not null
            && Shows(guide, request.MediaId.Value)
            && await _authorization.CanSeeAsync(guide, cancellationToken);
    }

    private static bool Shows(Guide guide, Guid mediaId) =>
        guide.MediaReferences.Any(media => media.MediaId == mediaId)
        || guide.Sections.Any(section => section.Blocks.Any(block => block.MediaId == mediaId));
}
