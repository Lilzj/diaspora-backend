using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Guides.Domain.Embassies;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Intelligence;
using Diaspora.Modules.Guides.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Guides.Application.Intelligence.EventHandlers;

/// <summary>
/// The only path by which a Trust decision reaches an authority's or a mission's verified badge.
/// <para>
/// <b>One projector for both registers, because a Trust decision does not say which it belongs
/// to.</b> It carries the subject's identifier and not its register — so the lookup has to try both.
/// Two projectors would both run on every Trust event on the platform and one of them would always
/// miss.
/// </para>
/// <para>
/// <b>Found by the subject and not by the case (24 Dec 2026).</b> A row names the last case it asked for, and an
/// earlier one may be the one that gave the badge. A message from before that date does not name the subject, and is
/// matched by its case.
/// </para>
/// <para>
/// <b>The badge comes with an approval and goes with the last check that stands.</b> Trust is asked what stands now, so
/// a second check that is refused takes nothing, and the order in which two answers arrive does not matter.
/// </para>
/// <para>
/// <b>A miss is silence, not an error.</b> Trust raises <c>Embassy</c> verifications for anybody who
/// wants them, and it raises phone, business and diaspora verifications several times a minute in a
/// healthy system. A projector that logged a warning for every event that was not its own would
/// produce continuous noise and hide the one that matters.
/// </para>
/// </summary>
public sealed class AuthorityVerificationProjector
{
    private readonly IIssuingAuthorityRepository _authorities;
    private readonly IEmbassyRepository _embassies;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IClock _clock;
    private readonly ILogger<AuthorityVerificationProjector> _logger;

    /// <summary>Which check stands, when Trust is loaded. Without it there are no decisions to project either.</summary>
    private readonly IMemberVerificationReader? _verifications;

    public AuthorityVerificationProjector(
        IIssuingAuthorityRepository authorities,
        IEmbassyRepository embassies,
        IUnitOfWork unitOfWork,
        IClock clock,
        ILogger<AuthorityVerificationProjector> logger,
        IMemberVerificationReader? verifications = null)
    {
        _authorities = authorities;
        _embassies = embassies;
        _unitOfWork = unitOfWork;
        _clock = clock;
        _logger = logger;
        _verifications = verifications;
    }

    /// <summary>
    /// Applies a decision to the subject it is about.
    /// </summary>
    /// <param name="verificationType">
    /// Trust's type name. Checked first because it is the cheap filter, and it is necessary but not
    /// sufficient — another consumer's <c>Embassy</c> verification carries the same type, so what
    /// actually decides is whether the subject is a row here.
    /// </param>
    /// <param name="verificationCaseId">The case Trust opened, stored at submission.</param>
    /// <param name="subjectId">The authority or the mission it is about. Null on a message from before 24 Dec 2026.</param>
    /// <param name="verified">Whether the claim held up.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task ApplyAsync(
        string? verificationType,
        Guid verificationCaseId,
        Guid? subjectId,
        bool verified,
        CancellationToken cancellationToken = default)
    {
        if (!AuthorityVerificationTypeMap.IsAuthorityVerification(verificationType))
        {
            return;
        }

        var now = _clock.UtcNow;

        // Archived ones too: a badge that Trust has taken back must not return with the row.
        var authority = subjectId is { } authorityId
            ? await _authorities.GetIncludingArchivedAsync(IssuingAuthorityId.From(authorityId), cancellationToken)
            : await _authorities.FindByVerificationCaseAsync(verificationCaseId, cancellationToken);

        if (authority is not null)
        {
            if (!await IsLastWordAsync(authority.Id.Value, verified, cancellationToken))
            {
                return;
            }

            authority.ApplyVerification(verified, now);

            await _unitOfWork.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Authority {AuthorityId} verification set to {Verified} from Trust case {CaseId}.",
                authority.Id.Value,
                verified,
                verificationCaseId);

            return;
        }

        var embassy = subjectId is { } embassyId
            ? await _embassies.GetIncludingArchivedAsync(EmbassyId.From(embassyId), cancellationToken)
            : await _embassies.FindByVerificationCaseAsync(verificationCaseId, cancellationToken);

        // None: somebody else's Embassy verification. Silence is correct.
        if (embassy is null || !await IsLastWordAsync(embassy.Id.Value, verified, cancellationToken))
        {
            return;
        }

        embassy.ApplyVerification(verified, now);

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Embassy {EmbassyId} verification set to {Verified} from Trust case {CaseId}.",
            embassy.Id.Value,
            verified,
            verificationCaseId);
    }

    /// <summary>
    /// Whether what this decision says is what Trust says of the subject now. A refusal is not, while an earlier check
    /// stands. Nor is an approval that has been withdrawn since: the news of that is on its way here.
    /// </summary>
    private async Task<bool> IsLastWordAsync(Guid subjectId, bool verified, CancellationToken cancellationToken)
    {
        var standing = _verifications is null
            ? null
            : await _verifications.FindStandingOnPageAsync(subjectId, cancellationToken);

        return verified == (standing is not null);
    }
}
