using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Trust.Application.Services;

/// <summary>
/// Trust's answer to <see cref="IPageNameChecks"/>, and for the reviewer of a name, whose page it is on (24 Dec 2026).
/// </summary>
public sealed class PageNameChecks : IPageNameChecks
{
    /// <summary>What the owner of a page reads on the check of a name that it does not wait for any more.</summary>
    public const string NameIsGone = "The page has changed, so nobody has to read this name any more.";

    private readonly IVerificationRequestRepository _verifications;
    private readonly IPageVerifications _pages;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;

    public PageNameChecks(
        IVerificationRequestRepository verifications,
        IPageVerifications pages,
        IUnitOfWork unitOfWork,
        IClock clock)
    {
        _verifications = verifications;
        _pages = pages;
        _unitOfWork = unitOfWork;
        _clock = clock;
    }

    public async Task<PageNameCheck?> FindAsync(
        Guid subjectId, string name, Guid ownerUserId, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(subjectId, Guid.Empty);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var now = _clock.UtcNow;
        var onPage = await _pages.ListOnAsync(subjectId, cancellationToken);
        var onOwner = await _verifications.ListGrantedAsync(UserId.From(ownerUserId), now, cancellationToken);
        var ofThisName = onPage.Where(check => check.SubjectName == name.Trim()).ToList();

        var read = ofThisName
            .Where(check => check.IsGranted(now))
            .Concat(onOwner
                .OnTheMember(VerificationType.Identity)
                .Where(check => check.SubjectName == name.Trim()))
            .LongestStanding();

        if (read is not null)
        {
            return Describe(read, PageNameState.Read);
        }

        return ofThisName
            .Where(check => check.Type == VerificationType.PageName)
            .OrderByDescending(check => check.SubmittedAt)
            .Select(check => StateOf(check.Status) is { } state ? Describe(check, state) : null)
            .FirstOrDefault(check => check is not null);
    }

    public async Task TakeBackOthersAsync(
        Guid subjectId, string? name, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(subjectId, Guid.Empty);

        var unread = await _pages.ListUnreadNamesOnAsync(subjectId, cancellationToken);
        var gone = unread.Where(check => check.SubjectName != name?.Trim()).ToList();

        if (gone.Count == 0)
        {
            return;
        }

        foreach (var check in gone)
        {
            check.TakeBack(NameIsGone, _clock.UtcNow);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// The check that stands behind the page whose name this one is about: the page's own, or else its owner's identity
    /// check. Null when none stands, and for a check on anything but a name.
    /// </summary>
    public async Task<VerificationRequest?> FindProofAsync(
        VerificationRequest check, CancellationToken cancellationToken = default)
    {
        if (check is not { Type: VerificationType.PageName, SubjectId: { } page })
        {
            return null;
        }

        var now = _clock.UtcNow;
        var onPage = await _pages.ListGrantedOnAsync(page, now, cancellationToken);

        if (onPage.BehindThePage().LongestStanding() is { } itsOwn)
        {
            return itsOwn;
        }

        var onOwner = await _verifications.ListGrantedAsync(check.UserId, now, cancellationToken);

        return onOwner.OnTheMember(VerificationType.Identity).LongestStanding();
    }

    private static PageNameCheck Describe(VerificationRequest check, PageNameState state) =>
        new()
        {
            VerificationId = check.Id.Value,
            State = state,
            At = check.ReviewedAt ?? check.SubmittedAt,
            Reason = check.RejectionDetails
        };

    /// <summary>
    /// Null for one that says nothing about the name, because it was taken back or has run out. One under appeal was
    /// refused, and is until the appeal is decided.
    /// </summary>
    private static PageNameState? StateOf(VerificationStatus status) => status switch
    {
        VerificationStatus.Rejected or VerificationStatus.Appealed => PageNameState.Refused,
        VerificationStatus.Revoked => PageNameState.Withdrawn,
        VerificationStatus.PartiallyApproved => PageNameState.AcceptedInPart,
        _ when VerificationWorkflow.IsOpen(status) => PageNameState.Waiting,
        _ => null
    };
}
