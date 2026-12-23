using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Creator.Domain.Grants;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Creator.Persistence;

/// <summary>
/// Which uploads a grant application names, for Media to ask before it deletes the ones nothing holds (23 Dec 2026).
/// </summary>
public sealed class GrantFilesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public GrantFilesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        // Both ways a client could write one down before the application settled on the first.
        var references = mediaIds
            .SelectMany(mediaId => new[] { mediaId.ToString("D"), MediaFileReference.To(mediaId) })
            .ToList();

        var attached = await _dbContext.Set<GrantApplication>()
            .AsNoTracking()
            .SelectMany(
                application => application.Attachments,
                (application, attachment) => new { application.Id, application.ApplicantUserId, attachment.Reference })
            .Where(row => references.Contains(row.Reference))
            .ToListAsync(cancellationToken);

        return
        [
            .. attached.Select(row => new FileInUse(
                MediaFileReference.Read(row.Reference)!.Value,
                MediaOwnerType.GrantApplication,
                row.Id.Value,
                MediaReferenceRoles.Attachment,
                [row.ApplicantUserId]))
        ];
    }
}
