using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Financial.Domain.Giving;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// The uploads that a fundraiser and its updates name, read from the text they keep them as (23 Dec 2026).
/// <para>
/// <b>The text itself is never rewritten.</b> The app asks Media for a picture by exactly what a fundraiser says, so a
/// reference in another spelling of the same identifier is one the app cannot open.
/// </para>
/// <para>Text that names no upload is not in the answer: there is no file to keep.</para>
/// </summary>
public static class FundraiserPictures
{
    /// <summary>
    /// Each picture a fundraiser shows, and what it is there. One that is in the gallery as well as on top is the cover.
    /// </summary>
    public static Dictionary<Guid, string> Of(Campaign fundraiser)
    {
        ArgumentNullException.ThrowIfNull(fundraiser);

        var pictures = InGallery(fundraiser.GalleryReferences);

        if (MediaFileReference.Read(fundraiser.CoverImageReference) is { } cover)
        {
            pictures[cover] = MediaReferenceRoles.Cover;
        }

        return pictures;
    }

    /// <summary>Each picture one update shows.</summary>
    public static Dictionary<Guid, string> Of(CampaignUpdate update)
    {
        ArgumentNullException.ThrowIfNull(update);

        return InGallery(update.Media);
    }

    private static Dictionary<Guid, string> InGallery(IEnumerable<string> references) =>
        references
            .Select(MediaFileReference.Read)
            .OfType<Guid>()
            .Distinct()
            .ToDictionary(picture => picture, _ => MediaReferenceRoles.Gallery);
}
