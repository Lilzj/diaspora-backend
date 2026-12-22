using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// Applies what Trust decided to the organization that asked (22 Dec 2026).
/// <para>
/// <b>Matched by Trust's case and by nothing else.</b> An outcome names a case and a member, and one
/// member may run several organizations, so each kept the case it was given when it asked. A case nobody
/// here asked for belongs to another module and is left alone.
/// </para>
/// <para>
/// A service, as in Marketplace, because the two handlers that share it may not depend on each other.
/// </para>
/// </summary>
public sealed class TrustOutcomeApplier
{
    private readonly IOrganizationRepository _organizations;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrustOutcomeApplier> _logger;

    public TrustOutcomeApplier(
        IOrganizationRepository organizations,
        IUnitOfWork unitOfWork,
        ILogger<TrustOutcomeApplier> logger)
    {
        _organizations = organizations;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ApplyAsync(
        Guid verificationId,
        OrganizationVerificationState state,
        string? badge,
        string? reason,
        DateTimeOffset decidedAt,
        CancellationToken cancellationToken)
    {
        var organization = await _organizations.FindByVerificationAsync(verificationId, cancellationToken);

        if (organization is null)
        {
            return;
        }

        organization.ApplyVerificationOutcome(state, verificationId, badge, reason, decidedAt);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Trust decision {State} applied to organization {OrganizationId}.", state, organization.Id.Value);
    }
}
