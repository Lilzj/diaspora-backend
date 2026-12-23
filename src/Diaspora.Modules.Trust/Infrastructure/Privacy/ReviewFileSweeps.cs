using Diaspora.Contracts.Media.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Operations.Recovery;

namespace Diaspora.Modules.Trust.Infrastructure.Privacy;

/// <summary>
/// Gives up the files of checks and appeals whose time is up (23 Dec 2026): the end of what
/// <see cref="ReviewFiles"/> promises.
/// <para>
/// The platform's retention worker runs it every hour, with the period of the <c>trust.evidence</c> policy. What it
/// lets go of is an upload nothing holds, and Media's own sweep deletes those: the file first, then its row. The check
/// keeps its record of what was sent, and what was decided.
/// </para>
/// </summary>
public sealed class ReviewFileRetention : IRetentionSweeper
{
    private readonly ReviewFiles _files;
    private readonly IUnitOfWork _unitOfWork;

    public ReviewFileRetention(ReviewFiles files, IUnitOfWork unitOfWork)
    {
        _files = files;
        _unitOfWork = unitOfWork;
    }

    public string Module => TrustModuleMetadata.Name;

    public string PolicyName => OperationalPolicyNames.Recovery.TrustEvidence;

    public string DataSet => "files sent for review";

    public Task<int> SweepAsync(
        DateTimeOffset olderThan, int batchSize, CancellationToken cancellationToken = default) =>
        _files.LetGoAsync(olderThan, batchSize, token => _unitOfWork.SaveChangesAsync(token), cancellationToken);
}

/// <summary>
/// Tells Media which uploads a check or an appeal still needs, before it deletes the ones nothing holds
/// (23 Dec 2026). What was sent before this module kept its files is kept from then on.
/// </summary>
public sealed class ReviewFilesInUse : IFilesInUse
{
    private readonly ReviewFiles _files;

    public ReviewFilesInUse(ReviewFiles files)
    {
        _files = files;
    }

    public async Task<IReadOnlyList<FileInUse>> FindAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default) =>
        [
            .. (await _files.ListNeededAsync(mediaIds, cancellationToken)).Select(file => new FileInUse(
                file.MediaId,
                MediaOwnerType.Verification,
                file.ReviewId,
                MediaReferenceRoles.VerificationEvidence,
                [file.SentBy.Value]))
        ];
}
