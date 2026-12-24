using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Marketplace.Domain;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;
using Diaspora.SharedKernel.Identity;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Marketplace.Application.Services;

/// <summary>
/// Applies a Trust outcome to the seller or the listing it is about.
/// <para>
/// <b>A service rather than a method on one of the handlers, and the reason is the container.</b>
/// Four Trust contracts land on two handler classes, and both need this. A handler that depended on
/// another handler would not resolve at all: MediatR registers a handler as
/// <c>INotificationHandler&lt;T&gt;</c> and not as its own concrete type, so the injection fails
/// during provider validation — at startup, taking every other module down with it. Extracting the
/// shared path is the fix, and it is the better shape anyway: handlers should not know about each
/// other.
/// </para>
/// <para>
/// <b>A badge comes with an approval and goes with the last check that stands (24 Dec 2026).</b> A page can be checked
/// more than once and names one case, so Trust is asked what stands now. That is also why the order of the news does
/// not matter: whichever answer is read last, it finds things as they are.
/// </para>
/// <para>
/// <b>Found by the page and not by the case,</b> because a page does not name every case it asked for. A page that
/// names none has never asked, or has given up what it had by changing its type, and hears nothing. An outcome about
/// anything else is ignored silently, because Trust serves every vertical and most of its decisions are none of B10's
/// business.
/// </para>
/// </summary>
public sealed class TrustOutcomeApplier
{
    private readonly ISellerProfileRepository _sellers;
    private readonly IMarketplaceListingRepository _listings;
    private readonly MarketplaceTrustVerificationProvider _trust;
    private readonly SellerNames _names;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrustOutcomeApplier> _logger;

    public TrustOutcomeApplier(
        ISellerProfileRepository sellers,
        IMarketplaceListingRepository listings,
        MarketplaceTrustVerificationProvider trust,
        SellerNames names,
        IUnitOfWork unitOfWork,
        ILogger<TrustOutcomeApplier> logger)
    {
        _sellers = sellers;
        _listings = listings;
        _trust = trust;
        _names = names;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task ApplyAsync(TrustOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);

        if (await FindSellerAsync(outcome, cancellationToken) is { TrustMark.VerificationId: not null } seller)
        {
            await ApplyToAsync(seller, outcome, cancellationToken);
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
            "Trust decision {State} applied in the marketplace for case {VerificationId}.",
            outcome.State,
            outcome.VerificationId);
    }

    /// <summary>
    /// A seller's page needs a person to have read its name as well (24 Dec 2026). Once whoever sells has been checked, it
    /// shows what became of the name until that has happened.
    /// </summary>
    private async Task ApplyToAsync(
        SellerProfile seller, TrustOutcome outcome, CancellationToken cancellationToken)
    {
        var standing = await _trust.FindStandingAsync(seller, cancellationToken);
        var name = await _trust.FindNameAsync(seller, seller.Identity, cancellationToken);
        var isOnItsMark = seller.TrustMark.Names(name?.VerificationId);

        if (standing is not null
            && name is not { State: PageNameState.Read }
            && (outcome.IsApproval || seller.IsVerified || isOnItsMark))
        {
            await _names.ShowAsync(seller, name, cancellationToken);
        }
        else if (standing is not null || !outcome.IsAboutAName)
        {
            // A page that waits for its name stops waiting once nobody stands behind it, so the news counts for that case.
            var stopsWaiting = standing is null
                && seller.TrustMark.State == ListingVerificationState.Pending
                && isOnItsMark;

            Apply(
                seller,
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
            page.ApplyVerificationDecision(
                outcome.State, outcome.VerificationId, badge: null, outcome.Reason, outcome.DecidedAt);
        }
    }

    /// <summary>
    /// A business and the name on any page by the profile, and somebody who sells as themselves by who they are: any
    /// check on their identity is one on the seller too. A check on the business says nothing about somebody who has
    /// stopped being one.
    /// </summary>
    private async Task<SellerProfile?> FindSellerAsync(TrustOutcome outcome, CancellationToken cancellationToken)
    {
        if (outcome.SubjectId is { } subjectId)
        {
            return await _sellers.GetAsync(SellerProfileId.From(subjectId), cancellationToken) is { } page
                && (outcome.IsAboutAName || page.Identity.Kind == SellerKind.Business)
                    ? page
                    : null;
        }

        if (outcome.VerificationType == MarketplaceTrustVerificationProvider.Identity
            && await _sellers.GetByUserAsync(
                UserId.From(outcome.MemberUserId), cancellationToken) is
                { Identity.Kind: not SellerKind.Business } seller)
        {
            return seller;
        }

        return await _sellers.GetByVerificationIdAsync(outcome.VerificationId, cancellationToken);
    }

    /// <summary>Also a listing that was deleted: it can come back, and then it says what stands.</summary>
    private Task<MarketplaceListing?> FindListingAsync(TrustOutcome outcome, CancellationToken cancellationToken) =>
        outcome.SubjectId is { } subjectId
            ? _listings.GetIncludingDeletedAsync(MarketplaceListingId.From(subjectId), cancellationToken)
            : _listings.GetByVerificationIdAsync(outcome.VerificationId, cancellationToken);
}
