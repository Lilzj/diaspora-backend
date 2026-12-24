using Diaspora.Application.Abstractions;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Trust.Application.Mapping;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Contracts.V1.Responses;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Trust.Application.Verifications;

/// <summary>
/// Applies the outcome of a verification that was approved and never granted anything.
/// <para>
/// <b>An approval is two writes, and only one of them is the status.</b> Marking a request
/// <c>Approved</c> is what a reviewer sees; recording the grant, paying the handler's award,
/// reconciling the badges and writing the member's journey is what the approval is <em>for</em>.
/// <c>ReviewVerification</c> does both. Anything that sets the status by another route does the
/// first and not the second, and the member is left holding an approved verification that
/// granted them nothing.
/// </para>
/// <para>
/// That is not hypothetical. The platform's first Admin was bootstrapped by hand in SQL — there
/// was no staff account to approve anything, and no route to make one — so their diaspora
/// verification reads <c>Approved</c> with an empty grant set, leaving them on the
/// <c>Basic</c> tier. <c>ViewerContextResolver</c> reads that tier, so Community treated the
/// platform's only Admin as an unverified member.
/// </para>
/// <para>
/// <b>It decides nothing.</b> A request that is not already <c>Approved</c> is refused, so this
/// cannot become a second way to approve something — the self-review rule stays where it is,
/// in the aggregate, guarding the decision. This only finishes a decision somebody else made.
/// </para>
/// <para>
/// <b>It is also how staff bring back a member whose account lost what the approval gave it</b> (23 Dec 2026).
/// The account takes the approval again wherever the member stands, so an approval that has run out is refused
/// here: nothing marks one as expired until something acts on it, and it still reads <c>Approved</c>.
/// </para>
/// </summary>
[RequirePermission(TrustPermissions.ReviewVerification)]
[Transactional]
public sealed record ReapplyVerificationOutcomeCommand : ICommand<VerificationResponse>
{
    public required Guid VerificationId { get; init; }
}

public sealed class ReapplyVerificationOutcomeCommandHandler
    : ICommandHandler<ReapplyVerificationOutcomeCommand, VerificationResponse>
{
    private readonly IVerificationRequestRepository _verifications;
    private readonly TrustProfileProvisioner _provisioner;
    private readonly VerificationGrantApplier _grants;
    private readonly BadgeEvaluator _badges;
    private readonly IErasedMemberCheck _erased;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly ILogger<ReapplyVerificationOutcomeCommandHandler> _logger;

    public ReapplyVerificationOutcomeCommandHandler(
        IVerificationRequestRepository verifications,
        TrustProfileProvisioner provisioner,
        VerificationGrantApplier grants,
        BadgeEvaluator badges,
        IErasedMemberCheck erased,
        IUnitOfWork unitOfWork,
        IClock clock,
        ITrustDecisionPublisher decisions,
        ILogger<ReapplyVerificationOutcomeCommandHandler> logger)
    {
        _verifications = verifications;
        _provisioner = provisioner;
        _grants = grants;
        _badges = badges;
        _erased = erased;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _decisions = decisions;
        _logger = logger;
    }

    public async Task<Result<VerificationResponse>> Handle(
        ReapplyVerificationOutcomeCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var verification = await _verifications.GetAsync(
            VerificationRequestId.From(request.VerificationId), cancellationToken);

        if (verification is null)
        {
            return Result.Failure<VerificationResponse>(TrustErrors.VerificationNotFound);
        }

        var now = _clock.UtcNow;

        if (verification.Status != VerificationStatus.Approved || !verification.IsGranted(now))
        {
            return Result.Failure<VerificationResponse>(TrustErrors.VerificationNotApproved);
        }

        // What this finishes is the standing of the member who asked, and they have deleted their account.
        if (await _erased.IsErasedAsync(verification.UserId.Value, cancellationToken))
        {
            return Result.Failure<VerificationResponse>(TrustErrors.ProfileNotFound);
        }

        var (profile, reputation) = await _provisioner.GetOrCreateBothAsync(
            verification.UserId, cancellationToken);

        var country = verification.TargetCountry ?? verification.ResidenceCountry;

        // Already applied, so there is nothing to finish. Refused rather than repeated. Paying
        // twice is now prevented twice over — CountryVerified is capped once per country, and the
        // award is keyed on the verification id — but a repeat would still append a second grant
        // and a second journey entry, which is the defect this module has produced three times
        // already. See ReputationAwardConsumers.
        if (AlreadyApplied(profile, verification.Type, country))
        {
            // The standing half arrived; the account half may not have. Until 7 Oct 2026 an
            // approval made without assigning the request first was refused by Identity's
            // ladder, so the member held a Verified tier on an account still waiting for a
            // decision. Re-sending the grant pays nothing and Identity accepts a repeat, so
            // this is the one part of a repair that is always safe to run again.
            if (verification.Type.VerifiesTheMember()
                && await _decisions.PublishAsync(
                    verification.UserId,
                    TrustDecisionOutcome.Granted,
                    $"{verification.Type} verification approved.",
                    "trust-engine",
                    cancellationToken))
            {
                _logger.LogWarning(
                    "Re-sent the approval of {Type} verification {VerificationId} to the account of {UserId}.",
                    verification.Type,
                    verification.Id.Value,
                    verification.UserId.Value);

                return Result.Success(verification.ToResponse());
            }

            return Result.Failure<VerificationResponse>(TrustErrors.VerificationAlreadyApplied);
        }

        await _grants.ApplyApprovalAsync(
            verification,
            "Your verification was approved. Its effect on your standing has now been applied.",
            now,
            cancellationToken);

        _badges.Reconcile(profile, reputation, profile.HasBadge(BadgeType.Moderator), now);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        if (verification.Type.VerifiesTheMember())
        {
            await _decisions.PublishAsync(
                verification.UserId,
                TrustDecisionOutcome.Granted,
                $"{verification.Type} verification approved.",
                "trust-engine",
                cancellationToken);
        }

        _logger.LogWarning(
            "Re-applied the outcome of {Type} verification {VerificationId} for {UserId}. "
            + "An approval reached the member's standing late, which means something set the "
            + "status outside ReviewVerification.",
            verification.Type,
            verification.Id.Value,
            verification.UserId.Value);

        return Result.Success(verification.ToResponse());
    }

    /// <summary>
    /// Whether this approval already reached the member's standing.
    /// <para>
    /// Country and residence claims are checked against the standing for <em>that</em> country
    /// rather than against the grant set, because the grant set is keyed by type: a member
    /// verified in one country holds <c>Country</c>, and a type-only check would refuse to
    /// finish an approval for their second one. That case is real — see the relocation flow.
    /// </para>
    /// <para>
    /// A check on a page gives the member nothing, so there is never anything left to apply (24 Dec 2026).
    /// </para>
    /// </summary>
    private static bool AlreadyApplied(TrustProfile profile, VerificationType type, string? country)
    {
        if (type.IsAboutAPage())
        {
            return true;
        }

        if (type is VerificationType.Country or VerificationType.Residence)
        {
            return country is not null
                && profile.Countries.Any(standing =>
                    string.Equals(standing.CountryCode, country, StringComparison.OrdinalIgnoreCase)
                    && standing.IsVerified);
        }

        return profile.Grants.Contains(type);
    }
}
