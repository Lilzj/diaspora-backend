using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.EntityFrameworkCore;
using MediaId = Diaspora.SharedKernel.Identity.MediaId;

namespace Diaspora.Modules.Community.Persistence;

/// <summary>
/// Which uploads a poll shows on its options, for Media to ask before it deletes the ones nothing holds (23 Dec 2026).
/// </summary>
public sealed class PollPicturesInUse : IFilesInUse
{
    private readonly DiasporaDbContext _dbContext;

    public PollPicturesInUse(DiasporaDbContext dbContext) => _dbContext = dbContext;

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        var pictures = mediaIds.Select(MediaId.From).ToList();

        var shown = await _dbContext.Set<CommunityPost>()
            .AsNoTracking()
            .Where(post => post.Poll != null)
            .SelectMany(
                post => post.Poll!.Options,
                (post, option) => new { post.Id, post.AuthorId, option.ImageMediaId })
            .Where(row => row.ImageMediaId != null && pictures.Contains(row.ImageMediaId))
            .ToListAsync(cancellationToken);

        return
        [
            .. shown.Select(row => new FileInUse(
                row.ImageMediaId!.Value,
                MediaOwnerType.CommunityUpdate,
                row.Id.Value,
                MediaReferenceRoles.Attachment,
                [row.AuthorId.Value]))
        ];
    }
}
