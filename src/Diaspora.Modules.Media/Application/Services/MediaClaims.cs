using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Errors;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Media.Application.Services;

/// <summary>
/// Claims files for the row that names them, in the same save as that row (23 Dec 2026).
/// <para>
/// <b>Asked before the row is saved, and answered for all of its files at once.</b> The attach command saves on its
/// own, so a module can only call it after its own save, which is too late to refuse the row. Here every file is looked
/// at first. One that is not the member's, or that belongs to something else, refuses them all, and nothing has changed.
/// </para>
/// <para>
/// <b>Nothing is saved here.</b> The claims go with the caller's own unit of work, which is this module's as well.
/// </para>
/// </summary>
public sealed class MediaClaims
{
    private readonly IMediaAssetRepository _assets;
    private readonly IClock _clock;

    public MediaClaims(IMediaAssetRepository assets, IClock clock)
    {
        _assets = assets;
        _clock = clock;
    }

    /// <summary>Claims these uploads of one member's for one owner: every one, or none.</summary>
    /// <param name="member">Who names them. A file has to be their upload, or one they were given to manage.</param>
    /// <param name="owner">What holds them from now on.</param>
    /// <param name="files">Each file, and what it is there.</param>
    /// <param name="sharing">
    /// Whether a file of the member's that something else holds may be named here as well, and stays with that.
    /// </param>
    /// <param name="cancellationToken">The usual.</param>
    public async Task<Result> ClaimAsync(
        UserId member,
        MediaOwner owner,
        IReadOnlyDictionary<Guid, string> files,
        bool sharing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(files);

        if (files.Count == 0)
        {
            return Result.Success();
        }

        var now = _clock.UtcNow;
        var found = (await _assets.GetManyAsync([.. files.Keys.Select(MediaId.From)], cancellationToken))
            .ToDictionary(asset => asset.Id.Value);

        // Somebody else's file and one that is gone get the same answer. Saying which would tell a member that an
        // identifier they guessed is a real file.
        if (files.Keys.Any(id => !found.TryGetValue(id, out var asset) || !asset.CanBeManagedBy(member, now)))
        {
            return Result.Failure(MediaErrors.NamedFileNotFound);
        }

        var free = found.Values.Where(asset => !asset.Owner.IsAssigned || asset.Owner.Equals(owner)).ToList();

        if ((free.Count < found.Count && !sharing) || !found.Values.All(asset => asset.MayBelongTo(owner)))
        {
            return Result.Failure(MediaErrors.NamedFileInUse);
        }

        foreach (var asset in free)
        {
            var claimed = asset.AttachTo(owner, files[asset.Id.Value]);

            if (claimed.IsFailure)
            {
                // Everything AttachTo refuses was ruled out above, before the first of them changed.
                throw new InvalidOperationException($"A file that was free could not be claimed: {claimed.Error.Code}.");
            }
        }

        return Result.Success();
    }

    /// <summary>
    /// Lets go of what one owner holds, except these files: a logo that was replaced, a document that was taken off a
    /// draft. Returns how many were let go of.
    /// </summary>
    public async Task<int> ReleaseAsync(
        MediaOwner owner, IReadOnlyCollection<Guid> except, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(except);

        var dropped = (await _assets.GetByOwnerAsync(owner, cancellationToken))
            .Where(asset => !except.Contains(asset.Id.Value))
            .ToList();

        dropped.ForEach(asset => asset.Release());

        return dropped.Count;
    }
}
