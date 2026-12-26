using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Domain;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Housing.Application.Services;

/// <summary>
/// Applies what Trust decided to the landlord or the property it is about (22 Dec 2026).
/// <para>
/// <b>A badge comes with an approval and goes with the last check that stands (24 Dec 2026).</b> A page can be checked
/// more than once and names one case, so Trust is asked what stands now. That is also why the order of the news does
/// not matter: whichever answer is read last, it finds things as they are.
/// </para>
/// <para>
/// <b>Found by the page and not by the case,</b> because a page does not name every case it asked for. A page that
/// names none has never asked, or has given up what it had, and hears nothing.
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
    private readonly LandlordNames _names;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrustOutcomeApplier> _logger;

    public TrustOutcomeApplier(
        ILandlordProfileRepository landlords,
        IHousingListingRepository listings,
        HousingTrustVerificationProvider trust,
        LandlordNames names,
        IUnitOfWork unitOfWork,
        ILogger<TrustOutcomeApplier> logger)
    {
        _landlords = landlords;
        _listings = listings;
        _trust = trust;
        _names = names;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ApplyAsync(TrustOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (await FindLandlordAsync(outcome, cancellationToken) is { TrustMark.VerificationId: not null } landlord)
        {
            await ApplyToAsync(landlord, outcome, cancellationToken);
        }
        else if (await FindListingAsync(outcome, cancellationToken) is { TrustMark.VerificationId: not null } listing)
        {
            Apply(listing, await _trust.FindStandingAsync(listing, cancellationToken), outcome);
        }
        else
        {
            return;
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Trust decision {State} applied in Housing for case {VerificationId}.",
            outcome.State,
            outcome.VerificationId);
    }

    /// <summary>
    /// A landlord's page needs a person to have read its name as well (24 Dec 2026). Once whoever lets has been checked,
    /// it shows what became of the name until that has happened.
    /// </summary>
    private async Task ApplyToAsync(
        LandlordProfile landlord, TrustOutcome outcome, CancellationToken cancellationToken)
    {
        var standing = await _trust.FindStandingAsync(landlord, cancellationToken);
        var name = await _trust.FindNameAsync(landlord, landlord.Identity, cancellationToken);
        var isOnItsMark = landlord.TrustMark.Names(name?.VerificationId);

        if (standing is not null
            && name is not { State: PageNameState.Read }
            && (outcome.IsApproval || landlord.IsVerified || isOnItsMark))
        {
            await _names.ShowAsync(landlord, name, cancellationToken);
        }
        else if (standing is not null || !outcome.IsAboutAName)
        {
            // A page that waits for its name stops waiting once nobody stands behind it, so the news counts for that case.
            var stopsWaiting = standing is null && landlord.TrustMark.IsPending && isOnItsMark;

            Apply(
                landlord,
                standing,
                stopsWaiting ? outcome with { VerificationId = name!.VerificationId } : outcome);
        }
    }

    /// <summary>
    /// A refusal, a withdrawal or an expiry never gives a badge, not even an earlier check's: only an approval does.
    /// Nor does an approval that no longer stands, whose withdrawal is on its way here.
    /// </summary>
    private static void Apply(ICheckedPage page, StandingVerification? standing, TrustOutcome outcome)
    {
        if (standing is not null && (outcome.IsApproval || page.TrustMark.IsVerified))
        {
            page.ApplyStandingVerification(
                standing.VerificationId, standing.VerificationType, standing.ApprovedAt, outcome.DecidedAt);
        }
        else if (!outcome.IsApproval)
        {
            page.ApplyVerificationOutcome(
                outcome.State, outcome.VerificationId, badge: null, outcome.Reason, outcome.DecidedAt);
        }
    }

    /// <summary>
    /// A business and the name on any page by the profile, and somebody who lets as themselves by who they are: any
    /// check on their identity is one on the landlord too.
    /// </summary>
    private async Task<LandlordProfile?> FindLandlordAsync(TrustOutcome outcome, CancellationToken cancellationToken)
    {
        if (outcome.SubjectId is { } subjectId)
        {
            return await _landlords.GetAsync(LandlordProfileId.From(subjectId), cancellationToken);
        }

        if (outcome.VerificationType == HousingTrustVerificationProvider.Identity
            && await _landlords.GetByUserAsync(
                UserId.From(outcome.MemberUserId), cancellationToken) is { IsBusiness: false } landlord)
        {
            return landlord;
        }

        return await _landlords.GetByVerificationIdAsync(outcome.VerificationId, cancellationToken);
    }

    /// <summary>Also a home that was deleted: it can come back, and then it says what stands.</summary>
    private Task<HousingListing?> FindListingAsync(TrustOutcome outcome, CancellationToken cancellationToken) =>
        outcome.SubjectId is { } subjectId
            ? _listings.GetIncludingDeletedAsync(HousingListingId.From(subjectId), cancellationToken)
            : _listings.GetByVerificationIdAsync(outcome.VerificationId, cancellationToken);
}
