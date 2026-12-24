using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Guides.Domain.Enums;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Infrastructure.Trust;
using Diaspora.Platform.Operations.Privacy;
using Microsoft.Extensions.Logging;

using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;

namespace Diaspora.Modules.Guides.Application.EventHandlers;

/// <summary>
/// Applies a Trust decision to the guide it is about.
/// <para>
/// <b>The only path to a verified mark in this module.</b> Nothing an author, a curator or a
/// staff member can do through B8's API reaches the two methods of <c>Guide</c> that it calls; the four
/// Trust event handlers call this, and nothing else does. That is ADR-002's separation applied to
/// a badge readers will act on — a verified guide about a visa deadline is advice somebody books
/// a flight around.
/// </para>
/// <para>
/// <b>A badge comes with an approval and goes with the last check that stands (24 Dec 2026).</b> A guide can be
/// checked more than once and names one case, so Trust is asked what stands now. That is also why the order of the
/// news does not matter: delivery is at-least-once and unordered, and whichever answer is read last finds things as
/// they are.
/// </para>
/// <para>
/// <b>Found by the guide and not by the case or the member.</b> It does not name every case it asked for, and an author
/// may have many guides. One that names no case has never asked, or has lost its claim with its author, and hears
/// nothing. A message from before 24 Dec 2026 does not name the guide, and is matched by its case.
/// </para>
/// <para>
/// <b>What became of a check is guarded on the event's timestamp</b>, inside the aggregate, so a refusal that is
/// redelivered does not replace what was decided since. <c>Guide.ApplyVerificationDecision</c> drops a stale decision
/// silently and reports success, because from the handler's point of view the message <em>was</em> processed correctly.
/// </para>
/// <para>
/// A decision about a verification type that has nothing to do with guides — phone possession,
/// business registration, diaspora eligibility — returns silently. That is the common case in a
/// healthy system, not an error.
/// </para>
/// <para>
/// <b>No reason is written about an author who has been erased (23 Dec 2026).</b> A guide other members built
/// on outlives its author with any badge it was granted, and Trust can still take that badge back. The mark
/// moves; the sentence was for the author, and no later erasure would come to clear it.
/// </para>
/// </summary>
public sealed class GuideTrustVerificationProjector
{
    private readonly IGuideRepository _guides;
    private readonly IErasedMemberCheck _erased;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<GuideTrustVerificationProjector> _logger;

    /// <summary>Which check stands, when Trust is loaded. Without it there are no decisions to project either.</summary>
    private readonly IMemberVerificationReader? _verifications;

    public GuideTrustVerificationProjector(
        IGuideRepository guides,
        IErasedMemberCheck erased,
        IUnitOfWork unitOfWork,
        ILogger<GuideTrustVerificationProjector> logger,
        IMemberVerificationReader? verifications = null)
    {
        _guides = guides;
        _erased = erased;
        _unitOfWork = unitOfWork;
        _logger = logger;
        _verifications = verifications;
    }

    public async Task ApplyAsync(
        Guid verificationId,
        Guid? subjectId,
        string verificationType,
        GuideVerificationState outcome,
        DateTimeOffset decidedAt,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (!GuideVerificationTypeMap.IsGuideVerification(verificationType))
        {
            return;
        }

        // Also a guide that was deleted: it can come back, and then it says what stands.
        var guide = subjectId is { } id
            ? await _guides.GetIncludingDeletedAsync(GuideId.From(id), cancellationToken)
            : await _guides.GetByVerificationIdAsync(verificationId, cancellationToken);

        if (guide is not { TrustMark.VerificationId: not null })
        {
            // Trust decided a guide verification and B8 holds no claim for it. Worth a warning:
            // it means either a submission this module never recorded, or a guide that was erased,
            // or lost its claim, with its author between submission and decision.
            _logger.LogWarning(
                "Trust verification {VerificationId} ({Type}) matched no guide claim.",
                verificationId,
                verificationType);

            return;
        }

        var standing = _verifications is null
            ? null
            : await _verifications.FindStandingOnPageAsync(guide.Id.Value, cancellationToken);

        var isApproval = outcome == GuideVerificationState.Verified;

        // A refusal, a withdrawal or an expiry never gives a badge, not even an earlier check's: only an approval does.
        // Nor does an approval that no longer stands, whose withdrawal is on its way here.
        if (standing is not null && (isApproval || guide.TrustMark.State == GuideVerificationState.Verified))
        {
            guide.ApplyStandingVerification(standing.VerificationId, standing.ApprovedAt, decidedAt);
        }
        else if (!isApproval)
        {
            if (reason is not null && await _erased.IsErasedAsync(guide.AuthorId.Value, cancellationToken))
            {
                reason = null;
            }

            guide.ApplyVerificationDecision(outcome, verificationId, badge: null, reason, decidedAt);
        }

        // Saved here, deliberately. An integration event handler runs out of band, in its own
        // scope, outside any command's unit of work — nothing else is going to commit this.
        await _unitOfWork.SaveChangesAsync(cancellationToken);
    }
}
