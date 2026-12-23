using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Marketplace.Persistence;

/// <summary>
/// Which uploads a seller's page shows, for Media to ask before it deletes the ones nothing holds (23 Dec 2026).
/// </summary>
public sealed class SellerPageFilesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public SellerPageFilesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var pages = await _dbContext.Set<SellerProfile>()
            .AsNoTracking()
            .Where(seller =>
                (seller.LogoMediaId != null && mediaIds.Contains(seller.LogoMediaId.Value)) ||
                (seller.BannerMediaId != null && mediaIds.Contains(seller.BannerMediaId.Value)))
            .Select(seller => new { seller.Id, seller.OwnerUserId, seller.LogoMediaId, seller.BannerMediaId })
            .ToListAsync(cancellationToken);

        return
        [
            .. pages
                .SelectMany(page => new[]
                {
                    (page.Id, page.OwnerUserId, MediaId: page.LogoMediaId, Role: MediaReferenceRoles.Logo),
                    (page.Id, page.OwnerUserId, MediaId: page.BannerMediaId, Role: MediaReferenceRoles.Banner)
                })
                .Where(file => file.MediaId is { } mediaId && mediaIds.Contains(mediaId))
                .Select(file => new FileInUse(
                    file.MediaId!.Value,
                    MediaOwnerType.SellerProfile,
                    file.Id.Value,
                    file.Role,
                    [file.OwnerUserId.Value]))
        ];
    }
}
