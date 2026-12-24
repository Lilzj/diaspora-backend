using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Marketplace.Contracts.V1.Requests;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Marketplace.Infrastructure.Trust;

/// <summary>
/// The one class in B10 that talks to Trust.
/// <para>
/// <b>It reaches Trust through the published <c>ITrustVerificationSubmission</c> contract in
/// <c>Diaspora.Contracts</c>, and holds no reference to the Trust module.</b> That is B3.0.2's
/// whole point, and an architecture test asserts it: consuming the contract must not mean
/// referencing the module that decides.
/// </para>
/// <para>
/// <b>What it may do is ask, and read what Trust decided before (24 Dec 2026).</b> Approval, rejection,
/// revocation, badge assignment and outcome publication are Trust's alone and are not reachable from
/// here — which is why the methods return a <see cref="MarketplaceVerificationCase"/> rather than a
/// decision, and why nothing in this file can set a <c>ListingTrustMark</c> to verified.
/// </para>
/// <para>
/// <b>The dependency is optional by design.</b> A deployment that does not load Trust has no
/// verification engine at all, so the contract is injected nullable and a missing implementation
/// degrades to "unavailable" rather than throwing. B7 and B9 do exactly the same, and it is the
/// difference between a module that cannot be verified and a platform that cannot start.
/// </para>
/// </summary>
public sealed class MarketplaceTrustVerificationProvider
{
    /// <summary>The check on a person, which is the check on somebody who sells as themselves.</summary>
    public const string Identity = "Identity";

    /// <summary>The check on the name a page shows. It says nothing about who is behind it (24 Dec 2026).</summary>
    public const string PageName = "PageName";

    private readonly ITrustVerificationSubmission? _submission;
    private readonly IMemberVerificationReader? _verifications;
    private readonly IPageNameChecks? _names;
    private readonly ILogger<MarketplaceTrustVerificationProvider> _logger;

    public MarketplaceTrustVerificationProvider(
        ILogger<MarketplaceTrustVerificationProvider> logger,
        ITrustVerificationSubmission? submission = null,
        IMemberVerificationReader? verifications = null,
        IPageNameChecks? names = null)
    {
        _submission = submission;
        _verifications = verifications;
        _names = names;
        _logger = logger;
    }

    /// <summary>Whether this deployment has a verification engine at all.</summary>
    public bool IsAvailable => _submission is not null;

    /// <summary>
    /// The approved check that verifies this seller, or null when none stands (24 Dec 2026): on the business, or on the
    /// person who sells as themselves.
    /// <para>
    /// For a badge that is there already. It answers nobody who asks for one: a business may have changed since it was
    /// checked, so somebody has to read what it sends now.
    /// </para>
    /// </summary>
    public async Task<StandingVerification?> FindStandingAsync(
        SellerProfile seller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);

        if (_verifications is null)
        {
            return null;
        }

        return IsBusiness(seller)
            ? await _verifications.FindStandingOnPageAsync(seller.Id.Value, cancellationToken)
            : await _verifications.FindStandingAsync(seller.OwnerUserId.Value, Identity, cancellationToken);
    }

    /// <summary>
    /// How far the reading of a name for this seller's page has come, or null when nobody has been asked to read it
    /// (24 Dec 2026). It may be a name the page is only about to have.
    /// </summary>
    public async Task<PageNameCheck?> FindNameAsync(
        SellerProfile seller, SellerIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(identity);

        return _names is null
            ? null
            : await _names.FindAsync(
                seller.Id.Value, identity.ShownName, seller.OwnerUserId.Value, cancellationToken);
    }

    /// <summary>
    /// Takes every name this page does not show any more off the reviewers' list (24 Dec 2026), and all of them once a
    /// change of type has ended what it asked for.
    /// </summary>
    public async Task TakeBackOtherNamesAsync(SellerProfile seller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);

        if (_names is not null)
        {
            await _names.TakeBackOthersAsync(
                seller.Id.Value,
                seller.TrustMark.VerificationId is null ? null : seller.Identity.ShownName,
                cancellationToken);
        }
    }

    /// <summary>The approved check on this listing, or null when none stands (24 Dec 2026).</summary>
    public async Task<StandingVerification?> FindStandingAsync(
        MarketplaceListing listing, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);

        return _verifications is null
            ? null
            : await _verifications.FindStandingOnPageAsync(listing.Id.Value, cancellationToken);
    }

    /// <summary>
    /// Asks Trust to verify a seller.
    /// <para>
    /// Submitted as <c>Business</c> or <c>Identity</c> according to what the seller declared,
    /// against the seller profile's own identifier — which is exactly the gap B3.0.2's subject
    /// model closed.
    /// </para>
    /// <para>
    /// <b>Somebody selling as themselves is checked as a person, and once is enough (24 Dec 2026).</b>
    /// When Trust has approved their identity, they are answered with that check. Anybody else sends a
    /// selfie with their document, or asks while an identity check of theirs is open, and the profile
    /// then hears that decision.
    /// </para>
    /// <para>
    /// <b>Once somebody has been checked, a name that nobody has read is all there is to ask about (24 Dec 2026).</b>
    /// What the seller sends goes to whoever reads the name, and none of it is required.
    /// </para>
    /// <para>
    /// The registration number and legal name go in the opaque metadata bag, where Trust displays
    /// them to a reviewer and never parses them. The moment Trust interpreted a key there it would
    /// have learned what a marketplace seller is, and the next vertical would need a Trust change.
    /// </para>
    /// </summary>
    public async Task<Result<MarketplaceVerificationCase>> SubmitSellerAsync(
        SellerProfile seller,
        UserId requestedBy,
        SubmitVerificationRequest? sent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(requestedBy);

        var isBusiness = IsBusiness(seller);

        return await AskAsync(isBusiness ? "Business" : Identity, async trust =>
        {
            var standing = await FindStandingAsync(seller, cancellationToken);
            var name = await FindNameAsync(seller, seller.Identity, cancellationToken);

            // A business that asks is checked again, because it may have changed, unless its page waits for its name alone.
            if (standing is not null
                && name is not { State: PageNameState.Read }
                && (!isBusiness || seller.TrustMark.Names(name?.VerificationId)))
            {
                return await SendAsync(trust, AboutTheName(seller, sent), cancellationToken);
            }

            if (standing is not null && !isBusiness)
            {
                return Result.Success(new MarketplaceVerificationCase
                {
                    VerificationId = standing.VerificationId,
                    Standing = standing
                });
            }

            return await SendAsync(
                trust,
                new TrustVerificationSubmissionRequest
                {
                    VerificationType = isBusiness ? "Business" : Identity,
                    SubmittedBy = requestedBy.Value,
                    // A business claim names the seller profile, because two shops owned by one member
                    // must be distinguishable — the gap B3.0.2's subject model closed. An individual
                    // claim names the member, because that is who is being identified.
                    Subject = isBusiness
                        ? TrustVerificationSubject.For(
                            TrustVerificationSubjectTypes.Business, seller.Id.Value, seller.Identity.ShownName)
                        : TrustVerificationSubject.For(
                            TrustVerificationSubjectTypes.Member, seller.OwnerUserId.Value),
                    Evidence = Evidence(sent, isBusiness ? "BusinessRegistration" : "NationalId"),
                    SelfieMediaId = isBusiness ? null : sent?.SelfieMediaId,
                    SupportingNotes = sent?.Notes,
                    RequestedBy = MarketplaceModuleMetadata.Name,
                    CountryCode = seller.PrimaryCountryCode,
                    Metadata = Describe(seller)
                },
                cancellationToken);
        });
    }

    /// <summary>
    /// Asks Trust to have the name on a seller's page read, with nothing for the seller to send (24 Dec 2026). For a page
    /// whose seller has been checked, and shows a name that nobody has read.
    /// </summary>
    public async Task<Result<MarketplaceVerificationCase>> SubmitNameAsync(
        SellerProfile seller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(seller);

        return await AskAsync(
            PageName, trust => SendAsync(trust, AboutTheName(seller, sent: null), cancellationToken));
    }

    private static bool IsBusiness(SellerProfile seller) =>
        seller.Identity.Kind == Domain.Enums.SellerKind.Business;

    /// <summary>
    /// The question whether the page may show its name. It is the seller's own, so it is filed under them, also when it is
    /// a rename or a decision of Trust's that brings it up.
    /// </summary>
    private static TrustVerificationSubmissionRequest AboutTheName(
        SellerProfile seller, SubmitVerificationRequest? sent) =>
        new()
        {
            VerificationType = PageName,
            SubmittedBy = seller.OwnerUserId.Value,
            Subject = TrustVerificationSubject.For(
                TrustVerificationSubjectTypes.SellerProfile, seller.Id.Value, seller.Identity.ShownName),
            Evidence = Evidence(sent, IsBusiness(seller) ? "BusinessRegistration" : "NationalId"),
            SupportingNotes = sent?.Notes,
            RequestedBy = MarketplaceModuleMetadata.Name,
            CountryCode = seller.PrimaryCountryCode,
            Metadata = Describe(seller)
        };

    /// <summary>What a reviewer is told of the seller: the name on their papers and the one on their page.</summary>
    private static Dictionary<string, string> Describe(SellerProfile seller)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["sellerName"] = seller.Identity.VerifiableName,
            ["shownAs"] = seller.Identity.ShownName,
            ["sellerKind"] = seller.Identity.Kind.ToString(),
            ["slug"] = seller.Slug.Value
        };

        if (seller.Identity.RegistrationNumber is { Length: > 0 } registration)
        {
            metadata["registrationNumber"] = registration;
        }

        if (seller.ProviderId is { } providerId)
        {
            metadata["providerId"] = providerId.ToString();
        }

        return metadata;
    }

    /// <summary>
    /// Asks Trust to vouch for a particular listing.
    /// <para>
    /// A listing-level claim is a narrower thing than a seller-level one — it says "this particular
    /// item is what it appears to be", which is the claim that matters on a high-value or
    /// counterfeit-prone item — and keeping the two subjects distinct is what lets a verified seller
    /// still have one listing reviewed.
    /// </para>
    /// <para>
    /// <b>A kind of its own since 24 Dec 2026.</b> It was filed as an <c>Organization</c>, and Trust badges a
    /// member by the kind of check they passed, so an item would have made an organisation of its seller.
    /// </para>
    /// <para>
    /// Only the seller knows whether a file is a receipt or a photo of the serial number. One without a name goes to
    /// Trust without one, and Trust answers with what it needs.
    /// </para>
    /// </summary>
    public async Task<Result<MarketplaceVerificationCase>> SubmitListingAsync(
        MarketplaceListing listing,
        SellerProfile seller,
        UserId requestedBy,
        SubmitVerificationRequest? sent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(requestedBy);

        var request = new TrustVerificationSubmissionRequest
        {
            VerificationType = "MarketplaceListing",
            SubmittedBy = requestedBy.Value,
            Subject = TrustVerificationSubject.For(
                TrustVerificationSubjectTypes.MarketplaceListing, listing.Id.Value),
            Evidence = Evidence(sent, unnamed: null),
            SupportingNotes = sent?.Notes,
            RequestedBy = MarketplaceModuleMetadata.Name,
            CountryCode = listing.Location.CountryCode,
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["listingTitle"] = listing.Title.Value,
                ["sellerId"] = listing.SellerId.Value.ToString(),

                // Whose name the papers should carry.
                ["sellerName"] = seller.Identity.VerifiableName,
                ["categoryKey"] = listing.CategoryKey,
                ["slug"] = listing.Slug.Value
            }
        };

        return await AskAsync(request.VerificationType, trust => SendAsync(trust, request, cancellationToken));
    }

    /// <summary>
    /// The papers, each named as what it is, or as <paramref name="unnamed"/> when nobody said. Trust reads one sent
    /// without a name as "Other", which none of these claims accepts.
    /// </summary>
    private static IReadOnlyList<TrustVerificationEvidence> Evidence(
        SubmitVerificationRequest? sent, string? unnamed) =>
    [
        .. (sent?.Documents ?? []).Select(document => new TrustVerificationEvidence
        {
            MediaId = document.MediaId,
            DocumentType = string.IsNullOrWhiteSpace(document.DocumentType) ? unnamed : document.DocumentType
        }),
        .. (sent?.EvidenceMediaIds ?? []).Select(mediaId => new TrustVerificationEvidence
        {
            MediaId = mediaId,
            DocumentType = unnamed
        })
    ];

    /// <summary>
    /// Sends the claim, with no correlation identifier. Trust already answers a repeated ask with the
    /// open case for the same subject. An identifier made from the profile or the listing would find a
    /// decided case as well, so whoever was refused once could never be checked again.
    /// </summary>
    private async Task<Result<MarketplaceVerificationCase>> SendAsync(
        ITrustVerificationSubmission trust,
        TrustVerificationSubmissionRequest request,
        CancellationToken cancellationToken)
    {
        var result = await trust.SubmitAsync(request, cancellationToken);

        if (result.IsFailure)
        {
            _logger.LogWarning(
                "Trust refused a {Type} verification for subject {SubjectId}: {Error}.",
                request.VerificationType,
                request.Subject.SubjectId,
                result.Error.Description);

            // Trust's own refusal reason is passed through unchanged. Replacing it with a
            // generic message would leave the claimant unable to fix what was wrong.
            return Result.Failure<MarketplaceVerificationCase>(result.Error);
        }

        return Result.Success(new MarketplaceVerificationCase
        {
            VerificationId = result.Value.VerificationId,
            IsAnswer = result.Value.IsAnswer,
            IsDuplicate = result.Value.IsDuplicate
        });
    }

    /// <summary>Asks Trust, and answers that it is unavailable when this deployment has none or it fails.</summary>
    private async Task<Result<MarketplaceVerificationCase>> AskAsync(
        string verificationType,
        Func<ITrustVerificationSubmission, Task<Result<MarketplaceVerificationCase>>> ask)
    {
        if (_submission is null)
        {
            return Result.Failure<MarketplaceVerificationCase>(MarketplaceErrors.VerificationUnavailable);
        }

        try
        {
            return await ask(_submission);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A Trust outage is unavailability, not a crash. See the summary.
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Submitting a {Type} verification to Trust failed.",
                verificationType);

            return Result.Failure<MarketplaceVerificationCase>(MarketplaceErrors.VerificationUnavailable);
        }
#pragma warning restore CA1031
    }
}

/// <summary>The case that an ask is on (24 Dec 2026).</summary>
public sealed record MarketplaceVerificationCase
{
    /// <summary>Trust's identifier for it.</summary>
    public required Guid VerificationId { get; init; }

    /// <summary>Whether the ask answered a reviewer who had wanted more.</summary>
    public bool IsAnswer { get; init; }

    /// <summary>Whether the case was open before, and the ask brought it nothing new.</summary>
    public bool IsDuplicate { get; init; }

    /// <summary>
    /// The check itself, when Trust had approved it before anybody asked from here, and somebody has read the name on the
    /// page. There is then no decision to wait for. Null while a reviewer still has to read something.
    /// </summary>
    public StandingVerification? Standing { get; init; }
}
