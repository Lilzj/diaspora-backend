using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Housing.Application.Services;

/// <summary>
/// Applies what Trust decided to the landlord or the property that asked (22 Dec 2026).
/// <para>
/// <b>Matched by Trust's case and by nothing else.</b> An outcome names a case and a member, and one
/// member may have a landlord profile and many properties, so each kept the case it was given when it
/// asked. A case nobody here asked for belongs to another module and is left alone.
/// </para>
/// <para>
/// A service, as in Marketplace, because the two handlers that share it may not depend on each other.
/// </para>
/// </summary>
public sealed class TrustOutcomeApplier
{
    private readonly ILandlordProfileRepository _landlords;
    private readonly IHousingListingRepository _listings;
    private readonly HousingTrustVerificationProvider _trust;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrustOutcomeApplier> _logger;

    public TrustOutcomeApplier(
        ILandlordProfileRepository landlords,
        IHousingListingRepository listings,
        HousingTrustVerificationProvider trust,
        IUnitOfWork unitOfWork,
        ILogger<TrustOutcomeApplier> logger)
    {
        _landlords = landlords;
        _listings = listings;
        _trust = trust;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ApplyAsync(
        Guid verificationId,
        HousingVerificationState state,
        string? badge,
        string? reason,
        DateTimeOffset decidedAt,
        CancellationToken cancellationToken)
    {
        if (await _landlords.GetByVerificationIdAsync(verificationId, cancellationToken) is { } landlord)
        {
            // The badge goes with the last check that gives it (24 Dec 2026). Trust is asked what stands now, because
            // the events of two checks arrive in no fixed order: the other one may be gone as well by the time this
            // is read, and nobody here listened to that.
            if (state is HousingVerificationState.Revoked or HousingVerificationState.Unverified
                && await _trust.FindStandingAsync(landlord, cancellationToken) is { } other)
            {
                landlord.ApplyStandingVerification(
                    other.VerificationId, other.VerificationType, other.ApprovedAt, decidedAt);
            }
            else
            {
                landlord.ApplyVerificationOutcome(state, verificationId, badge, reason, decidedAt);
            }
        }
        else if (await _listings.GetByVerificationIdAsync(verificationId, cancellationToken) is { } listing)
        {
            listing.ApplyVerificationOutcome(state, verificationId, badge, reason, decidedAt);
        }
        else
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Trust decision {State} applied in Housing for case {VerificationId}.", state, verificationId);
    }
}
