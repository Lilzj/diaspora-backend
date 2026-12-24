using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Financial.Application.Campaigns;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Financial.Persistence;

/// <summary>
/// Which uploads fundraisers and their updates show, for Media to ask before it deletes the ones nothing holds
/// (23 Dec 2026).
/// <para>
/// Whatever state a fundraiser is in: a draft still needs its cover, and so does one that staff took down and may
/// restore.
/// </para>
/// <para>
/// Whose upload it may be is whoever started the fundraiser, or wrote the update. A row does not say who else of an
/// organisation put a picture on it.
/// </para>
/// </summary>
public sealed class FundraiserPicturesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public FundraiserPicturesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        // Several pictures are kept as one piece of text. The database finds the rows that hold one of these
        // identifiers, and what a row names is read here.
        var names = mediaIds.Select(mediaId => mediaId.ToString("D")).ToList();

#pragma warning disable CA1304, CA1311, CA1862 // Inside an expression tree: EF translates ToLower to SQL lower().
        var fundraisers = await _dbContext.Set<Campaign>()
            .AsNoTracking()
            .AsSplitQuery()
            .Where(fundraiser => names.Any(name =>
                (fundraiser.CoverImageReference != null && fundraiser.CoverImageReference.ToLower().Contains(name))
                || fundraiser.Gallery.ToLower().Contains(name)))
            .ToListAsync(cancellationToken);

        var updates = await _dbContext.Set<CampaignUpdate>()
            .AsNoTracking()
            .Where(update => names.Any(name => update.MediaReferences.ToLower().Contains(name)))
            .ToListAsync(cancellationToken);
#pragma warning restore CA1304, CA1311, CA1862

        return
        [
            .. fundraisers.SelectMany(fundraiser => InUse(
                FundraiserPictures.Of(fundraiser),
                MediaOwnerType.Fundraiser,
                fundraiser.Id.Value,
                fundraiser.OrganizerUserId)),
            .. updates.SelectMany(update => InUse(
                FundraiserPictures.Of(update),
                MediaOwnerType.FundraiserUpdate,
                update.Id.Value,
                update.AuthorUserId))
        ];

        IEnumerable<FileInUse> InUse(
            Dictionary<Guid, string> pictures, MediaOwnerType ownerType, Guid ownerId, Guid member) =>
            pictures
                .Where(picture => mediaIds.Contains(picture.Key))
                .Select(picture => new FileInUse(picture.Key, ownerType, ownerId, picture.Value, [member]));
    }
}
