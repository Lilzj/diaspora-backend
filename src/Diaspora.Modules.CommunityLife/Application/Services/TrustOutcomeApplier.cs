using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Applies what Trust decided to the organization it is about (22 Dec 2026).
/// <para>
/// <b>A badge comes with an approval and goes with the last check that stands (24 Dec 2026).</b> An organization can be
/// checked more than once, by more than one of the people who run it, and names one case. So Trust is asked what stands
/// now. That is also why the order of the news does not matter: whichever answer is read last, it finds things as they
/// are.
/// </para>
/// <para>
/// <b>Found by the organization and not by the case or the member.</b> It does not name every case it asked for, and one
/// member may run several. One that names no case has never asked, and hears nothing.
/// </para>
/// <para>
/// A service, as in Marketplace, because the two handlers that share it may not depend on each other.
/// </para>
/// </summary>
public sealed class TrustOutcomeApplier
{
    private readonly IOrganizationRepository _organizations;
    private readonly CommunityLifeTrustProvider _trust;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrustOutcomeApplier> _logger;

    public TrustOutcomeApplier(
        IOrganizationRepository organizations,
        CommunityLifeTrustProvider trust,
        IUnitOfWork unitOfWork,
        ILogger<TrustOutcomeApplier> logger)
    {
        _organizations = organizations;
        _trust = trust;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ApplyAsync(TrustOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (await FindAsync(outcome, cancellationToken) is not { TrustMark.VerificationId: not null } organization)
        {
            return;
        }

        var standing = await _trust.FindStandingAsync(organization, cancellationToken);

        // A refusal, a withdrawal or an expiry never gives a badge, not even an earlier check's: only an approval does.
        // Nor does an approval that no longer stands, whose withdrawal is on its way here.
        if (standing is not null && (outcome.IsApproval || organization.TrustMark.IsVerified))
        {
            organization.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, outcome.DecidedAt);
        }
        else if (!outcome.IsApproval)
        {
            organization.ApplyVerificationOutcome(
                outcome.State, outcome.VerificationId, badge: null, outcome.Reason, outcome.DecidedAt);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Trust decision {State} applied to organization {OrganizationId}.",
            outcome.State,
            organization.Id.Value);
    }

    /// <summary>Also one that was deleted: it can come back, and then it says what stands.</summary>
    private Task<Organization?> FindAsync(TrustOutcome outcome, CancellationToken cancellationToken) =>
        outcome.SubjectId is { } subjectId
            ? _organizations.GetIncludingDeletedAsync(OrganizationId.From(subjectId), cancellationToken)
            : _organizations.FindByVerificationAsync(outcome.VerificationId, cancellationToken);
}
