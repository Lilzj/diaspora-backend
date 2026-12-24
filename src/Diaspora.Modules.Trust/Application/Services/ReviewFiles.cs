using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>
/// The files a check or an appeal was sent with (23 Dec 2026): kept from the moment it is sent, and given up once
/// nobody has to look at them any more.
/// <para>
/// <b>How long that is.</b> For as long as the check or the appeal is open, and after its answer for the period of the
/// <c>trust.evidence</c> policy: thirty days, which is what the app promises where a document is uploaded. An appeal
/// against the answer opens the check again, and its files stay for that as well. A file that two checks name stays for
/// the longer of the two.
/// </para>
/// <para>
/// <b>Asked in three places, answered here.</b> The retention sweep lets go of what is no longer needed, Media asks
/// before it deletes an upload nothing holds, and a reader is offered no link once the time is up. If the first two
/// disagreed, a document would be let go of and taken back for ever.
/// </para>
/// <para>
/// <b>Only what the member uploaded themselves.</b> A check names what a client sent. One that names somebody else's
/// file, or a file that is gone, is refused before anything is saved.
/// </para>
/// </summary>
public sealed class ReviewFiles
{
    private readonly IVerificationRequestRepository _verifications;
    private readonly IAppealRepository _appeals;
    private readonly IEnumerable<IReviewFileKeeper> _keepers;
    private readonly IOperationalPolicyCatalog _policies;
    private readonly IClock _clock;

    public ReviewFiles(
        IVerificationRequestRepository verifications,
        IAppealRepository appeals,
        IEnumerable<IReviewFileKeeper> keepers,
        IOperationalPolicyCatalog policies,
        IClock clock)
    {
        _verifications = verifications;
        _appeals = appeals;
        _keepers = keepers;
        _policies = policies;
        _clock = clock;
    }

    /// <summary>
    /// Keeps what a member sent with a check: their documents and their selfie, all or none.
    /// </summary>
    /// <returns>
    /// False when one of them names no upload, or one that is not theirs, or one that is gone, or one they uploaded for an
    /// appeal. Nothing is kept then, and the caller refuses the check.
    /// </returns>
    public Task<bool> KeepAsync(VerificationRequest verification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return KeepAsync(verification, FilesOf(verification), cancellationToken);
    }

    /// <summary>
    /// Keeps what an answer to a reviewer adds to a check (23 Dec 2026), and asks about nothing else: an earlier file may
    /// be gone, and that is no reason to refuse the new one.
    /// </summary>
    /// <param name="waiting">The check, without the answer.</param>
    /// <param name="answered">What the check would be with it.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>False as above, and then the answer is refused.</returns>
    public Task<bool> KeepAsync(
        VerificationRequest waiting, VerificationRequest answered, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(waiting);
        ArgumentNullException.ThrowIfNull(answered);

        return KeepAsync(
            waiting, FilesOf(answered).Where(reference => !waiting.HasFile(reference)), cancellationToken);
    }

    /// <summary>
    /// Keeps what a member attached to an appeal. An attachment that names no upload is not a file anybody could keep:
    /// it stays the text it is, and does not cost a member their appeal.
    /// </summary>
    /// <returns>False when one of them is not theirs, or is gone.</returns>
    public Task<bool> KeepAsync(Appeal appeal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(appeal);

        return KeepAsync(
            appeal.Id.Value,
            appeal.UserId,
            appeal.EvidenceKeys.Select(MediaFileReference.Read),
            isAppeal: true,
            cancellationToken);
    }

    /// <summary>Whether the files of a check are still there to be read.</summary>
    public bool AreKept(VerificationRequest verification)
    {
        ArgumentNullException.ThrowIfNull(verification);

        return IsNeeded(
            VerificationWorkflow.IsOpen(verification.Status),
            verification.ReviewedAt ?? verification.SubmittedAt,
            AnsweredSince());
    }

    /// <summary>Whether the files of an appeal are still there to be read.</summary>
    public bool AreKept(Appeal appeal)
    {
        ArgumentNullException.ThrowIfNull(appeal);

        return IsNeeded(appeal.IsOpen, appeal.ResolvedAt ?? appeal.SubmittedAt, AnsweredSince());
    }

    /// <summary>Which of these uploads a check or an appeal needs now, and which one it is.</summary>
    public Task<IReadOnlyList<ReviewFile>> ListNeededAsync(
        IReadOnlyCollection<Guid> mediaIds, CancellationToken cancellationToken = default) =>
        ListNeededAsync(mediaIds, AnsweredSince(), cancellationToken);

    /// <summary>
    /// Lets go of the files whose time is up, a batch at a time, oldest first. Media deletes them with the other uploads
    /// nothing holds.
    /// </summary>
    /// <param name="answeredBefore">Files whose last answer came before this are no longer needed.</param>
    /// <param name="most">Where one pass stops.</param>
    /// <param name="save">Saves what has been let go of so far, so that the next batch is read without it.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>How many were let go of.</returns>
    public async Task<int> LetGoAsync(
        DateTimeOffset answeredBefore,
        int most,
        Func<CancellationToken, Task> save,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(save);

        if (_keepers.FirstOrDefault() is not { } keeper)
        {
            return 0;
        }

        const int BatchSize = 100;

        var letGo = 0;
        var passedOver = 0;

        while (letGo < most)
        {
            // Nothing uploaded since then can belong to a review that was answered before it.
            var kept = await keeper.ListKeptAsync(answeredBefore, passedOver, BatchSize, cancellationToken);

            if (kept.Count == 0)
            {
                break;
            }

            var needed = (await ListNeededAsync(kept, answeredBefore, cancellationToken))
                .Select(file => file.MediaId)
                .ToHashSet();

            var released = await keeper.LetGoAsync(
                [.. kept.Where(upload => !needed.Contains(upload)).Take(most - letGo)], cancellationToken);

            await save(cancellationToken);

            letGo += released;
            passedOver += kept.Count - released;
        }

        return letGo;
    }

    private static IEnumerable<string?> FilesOf(VerificationRequest verification) =>
        verification.Documents
            .Select(document => document.StorageKey)
            .Append(verification.SelfieStorageKey)
            .Where(reference => !string.IsNullOrWhiteSpace(reference));

    private async Task<bool> KeepAsync(
        VerificationRequest verification, IEnumerable<string?> references, CancellationToken cancellationToken)
    {
        var uploads = references.Select(MediaFileReference.Read).ToList();

        return uploads.TrueForAll(upload => upload is not null)
            && await KeepAsync(
                verification.Id.Value, verification.UserId, uploads, isAppeal: false, cancellationToken);
    }

    private async Task<bool> KeepAsync(
        Guid reviewId, UserId sentBy, IEnumerable<Guid?> uploads, bool isAppeal, CancellationToken cancellationToken)
    {
        var mediaIds = uploads.OfType<Guid>().Distinct().ToList();

        if (mediaIds.Count == 0)
        {
            return true;
        }

        var keeper = _keepers.FirstOrDefault()
            ?? throw new InvalidOperationException(
                "Nothing on this host keeps the files a review is sent with, so they would be deleted before anybody "
                + "saw them. The Media module does it; check that it is loaded.");

        return await keeper.KeepAsync(reviewId, sentBy.Value, mediaIds, isAppeal, cancellationToken);
    }

    private async Task<IReadOnlyList<ReviewFile>> ListNeededAsync(
        IReadOnlyCollection<Guid> mediaIds, DateTimeOffset? answeredSince, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mediaIds);

        if (mediaIds.Count == 0)
        {
            return [];
        }

        var checks = await _verifications.ListFilesAsync(mediaIds, cancellationToken);
        var appeals = await _appeals.ListFilesAsync(mediaIds, answeredSince, cancellationToken);

        return [.. checks.Concat(appeals).Where(file => IsNeeded(file.IsOpen, file.AnsweredAt, answeredSince))];
    }

    /// <summary>The rule.</summary>
    private static bool IsNeeded(bool isOpen, DateTimeOffset answeredAt, DateTimeOffset? answeredSince) =>
        isOpen || answeredSince is null || answeredAt >= answeredSince;

    /// <summary>
    /// What was answered before this has had its time. Null when the policy sets no period: nothing is let go of then,
    /// by the retention sweep either.
    /// </summary>
    private DateTimeOffset? AnsweredSince() =>
        _policies.Find<RecoveryPolicy>(OperationalPolicyNames.Recovery.TrustEvidence)?.RetentionPeriod is { } period
            ? _clock.UtcNow - period
            : null;
}
