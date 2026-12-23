using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;
using MediaId = Diaspora.SharedKernel.Identity.MediaId;

namespace Diaspora.Modules.Providers.Persistence;

/// <summary>
/// Which uploads a business's licences are evidenced by, for Media to ask before it deletes the ones nothing holds
/// (23 Dec 2026).
/// </summary>
public sealed class LicenceFilesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public LicenceFilesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var files = mediaIds.Select(MediaId.From).ToList();

        var businesses = await _dbContext.Set<Provider>()
            .AsNoTracking()
            .AsSplitQuery()
            .Where(provider => provider.Certifications.Any(licence =>
                licence.EvidenceMediaId != null && files.Contains(licence.EvidenceMediaId)))
            .ToListAsync(cancellationToken);

        return
        [
            .. businesses.SelectMany(provider => provider.Certifications
                .Where(licence => licence.EvidenceMediaId is { } file && files.Contains(file))
                .Select(licence => new FileInUse(
                    licence.EvidenceMediaId!.Value,
                    MediaOwnerType.Provider,
                    provider.Id.Value,
                    ProviderMediaRole.Certificate,
                    [.. provider.Members.Select(member => member.UserId.Value)])))
        ];
    }
}
