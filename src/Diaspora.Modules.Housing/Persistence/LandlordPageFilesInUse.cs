using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Housing.Persistence;

/// <summary>
/// Which uploads a landlord's page shows, for Media to ask before it deletes the ones nothing holds (23 Dec 2026).
/// </summary>
public sealed class LandlordPageFilesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public LandlordPageFilesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var pages = await _dbContext.Set<LandlordProfile>()
            .AsNoTracking()
            .Where(landlord => landlord.LogoMediaId != null && mediaIds.Contains(landlord.LogoMediaId.Value))
            .Select(landlord => new { landlord.Id, landlord.OwnerUserId, landlord.LogoMediaId })
            .ToListAsync(cancellationToken);

        return
        [
            .. pages.Select(page => new FileInUse(
                page.LogoMediaId!.Value,
                MediaOwnerType.LandlordProfile,
                page.Id.Value,
                MediaReferenceRoles.Logo,
                [page.OwnerUserId.Value]))
        ];
    }
}
