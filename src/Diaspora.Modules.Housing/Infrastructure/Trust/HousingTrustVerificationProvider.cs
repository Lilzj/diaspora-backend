using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.Housing.Contracts.V1.Requests;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Housing.Infrastructure.Trust;

/// <summary>
/// The one class in B11 that talks to Trust.
/// <para>
/// <b>It reaches Trust through the published <c>ITrustVerificationSubmission</c> contract in
/// <c>Diaspora.Contracts</c>, and holds no reference to the Trust module.</b> That is B3.0.2's
/// whole point, and an architecture test asserts it: consuming the contract must not mean
/// referencing the module that decides.
/// </para>
/// <para>
/// <b>What it may do is ask, and read what Trust decided before (24 Dec 2026).</b> Approval, rejection,
/// revocation, badge assignment and outcome publication are Trust's alone and are not reachable from
/// here — which is why the methods return a <see cref="HousingVerificationCase"/> rather than a decision,
/// and why nothing in this file can set a <c>HousingTrustMark</c> to verified.
/// </para>
/// <para>
/// <b>Why a verified landlord matters more here than a verified seller does in B10.</b> A
/// marketplace badge tells a buyer a second-hand bicycle is probably real. A housing badge tells
/// somebody who has not yet arrived in the country that the person asking for a deposit exists and
/// owns the property — which is the single claim that a rental advance-fee fraud has to defeat.
/// Getting the subject model right is therefore not bookkeeping: a business claim names the
/// landlord profile so two agencies run by one member stay distinguishable, and an individual claim
/// names the member because that is who is being identified.
/// </para>
/// <para>
/// <b>The dependency is optional by design.</b> A deployment that does not load Trust has no
/// verification engine at all, so the contract is injected nullable and a missing implementation
/// degrades to "unavailable" rather than throwing. B7, B9 and B10 do exactly the same.
/// </para>
/// </summary>
public sealed class HousingTrustVerificationProvider
{
    /// <summary>The check on a person, which is the check on somebody who lets as themselves.</summary>
    public const string Identity = "Identity";

    /// <summary>The check on the name a page shows. It says nothing about who is behind it (24 Dec 2026).</summary>
    public const string PageName = "PageName";

    private readonly ITrustVerificationSubmission? _submission;
    private readonly IMemberVerificationReader? _verifications;
    private readonly IPageNameChecks? _names;
    private readonly ILogger<HousingTrustVerificationProvider> _logger;

    public HousingTrustVerificationProvider(
        ILogger<HousingTrustVerificationProvider> logger,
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
    /// The approved check that verifies this landlord, or null when none stands (24 Dec 2026): on the business, or on
    /// the person who lets as themselves.
    /// <para>
    /// For a badge that is there already. It answers nobody who asks for one: a business may have changed since it was
    /// checked, so somebody has to read what it sends now.
    /// </para>
    /// </summary>
    public async Task<StandingVerification?> FindStandingAsync(
        LandlordProfile landlord, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);

        if (_verifications is null)
        {
            return null;
        }

        return landlord.IsBusiness
            ? await _verifications.FindStandingOnPageAsync(landlord.Id.Value, cancellationToken)
            : await _verifications.FindStandingAsync(landlord.OwnerUserId.Value, Identity, cancellationToken);
    }

    /// <summary>
    /// How far the reading of a name for this landlord's page has come, or null when nobody has been asked to read it
    /// (24 Dec 2026). It may be a name the page is only about to have.
    /// </summary>
    public async Task<PageNameCheck?> FindNameAsync(
        LandlordProfile landlord, LandlordIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);
        ArgumentNullException.ThrowIfNull(identity);

        return _names is null
            ? null
            : await _names.FindAsync(
                landlord.Id.Value, identity.ShownName, landlord.OwnerUserId.Value, cancellationToken);
    }

    /// <summary>Takes every name this page does not show any more off the reviewers' list (24 Dec 2026).</summary>
    public async Task TakeBackOtherNamesAsync(
        LandlordProfile landlord, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);

        if (_names is not null)
        {
            await _names.TakeBackOthersAsync(landlord.Id.Value, landlord.Identity.ShownName, cancellationToken);
        }
    }

    /// <summary>The approved check on this property, or null when none stands (24 Dec 2026).</summary>
    public async Task<StandingVerification?> FindStandingAsync(
        HousingListing listing, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);

        return _verifications is null
            ? null
            : await _verifications.FindStandingOnPageAsync(listing.Id.Value, cancellationToken);
    }

    /// <summary>
    /// Asks Trust to verify a landlord.
    /// <para>
    /// Submitted as <c>Business</c> or <c>Identity</c> according to what the landlord declared,
    /// against the landlord profile's own identifier for a business and against the member for an
    /// individual — exactly the gap B3.0.2's subject model closed.
    /// </para>
    /// <para>
    /// <b>An individual is checked as a person, and once is enough (24 Dec 2026).</b> Somebody whose identity
    /// Trust has approved is answered with that check. Anybody else sends a selfie with their document, or
    /// asks while an identity check of theirs is open, and the profile then hears that decision.
    /// </para>
    /// <para>
    /// <b>Once somebody has been checked, a name that nobody has read is all there is to ask about (24 Dec 2026).</b>
    /// What the landlord sends goes to whoever reads the name, and none of it is required.
    /// </para>
    /// <para>
    /// The registration number and legal name go in the opaque metadata bag, where Trust displays
    /// them to a reviewer and never parses them. The moment Trust interpreted a key there it would
    /// have learned what a landlord is, and the next vertical would need a Trust change.
    /// </para>
    /// </summary>
    public async Task<Result<HousingVerificationCase>> SubmitLandlordAsync(
        LandlordProfile landlord,
        UserId requestedBy,
        SubmitHousingVerificationRequest sent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);
        ArgumentNullException.ThrowIfNull(requestedBy);
        ArgumentNullException.ThrowIfNull(sent);

        var isBusiness = landlord.IsBusiness;

        return await AskAsync(isBusiness ? "Business" : Identity, async trust =>
        {
            var standing = await FindStandingAsync(landlord, cancellationToken);
            var name = await FindNameAsync(landlord, landlord.Identity, cancellationToken);

            // A business that asks is checked again, because it may have changed, unless its page waits for its name alone.
            if (standing is not null
                && name is not { State: PageNameState.Read }
                && (!isBusiness || landlord.TrustMark.Names(name?.VerificationId)))
            {
                return await SendAsync(trust, AboutTheName(landlord, sent), cancellationToken);
            }

            if (standing is not null && !isBusiness)
            {
                return Result.Success(new HousingVerificationCase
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
                    Subject = isBusiness
                        ? TrustVerificationSubject.For(
                            TrustVerificationSubjectTypes.Business, landlord.Id.Value, landlord.Identity.ShownName)
                        : TrustVerificationSubject.For(
                            TrustVerificationSubjectTypes.Member, landlord.OwnerUserId.Value),
                    Evidence = Evidence(sent, isBusiness ? "BusinessRegistration" : "NationalId"),
                    SelfieMediaId = isBusiness ? null : sent.SelfieMediaId,
                    SupportingNotes = sent.Notes,
                    RequestedBy = HousingModuleMetadata.Name,
                    CountryCode = landlord.PrimaryCountryCode,
                    Metadata = Describe(landlord)
                },
                cancellationToken);
        });
    }

    /// <summary>
    /// Asks Trust to have the name on a landlord's page read, with nothing for the landlord to send (24 Dec 2026). For a
    /// page whose landlord has been checked, and shows a name that nobody has read.
    /// </summary>
    public async Task<Result<HousingVerificationCase>> SubmitNameAsync(
        LandlordProfile landlord, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(landlord);

        return await AskAsync(
            PageName,
            trust => SendAsync(
                trust, AboutTheName(landlord, new SubmitHousingVerificationRequest()), cancellationToken));
    }

    /// <summary>
    /// The question whether the page may show its name. It is the landlord's own, so it is filed under them, also when it
    /// is a rename or a decision of Trust's that brings it up.
    /// </summary>
    private static TrustVerificationSubmissionRequest AboutTheName(
        LandlordProfile landlord, SubmitHousingVerificationRequest sent) =>
        new()
        {
            VerificationType = PageName,
            SubmittedBy = landlord.OwnerUserId.Value,
            Subject = TrustVerificationSubject.For(
                TrustVerificationSubjectTypes.LandlordProfile, landlord.Id.Value, landlord.Identity.ShownName),
            Evidence = Evidence(sent, landlord.IsBusiness ? "BusinessRegistration" : "NationalId"),
            SupportingNotes = sent.Notes,
            RequestedBy = HousingModuleMetadata.Name,
            CountryCode = landlord.PrimaryCountryCode,
            Metadata = Describe(landlord)
        };

    /// <summary>What a reviewer is told of the landlord: the name on their papers and the one on their page.</summary>
    private static Dictionary<string, string> Describe(LandlordProfile landlord)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["landlordName"] = landlord.Identity.VerifiableName,
            ["shownAs"] = landlord.Identity.ShownName,
            ["landlordKind"] = landlord.Identity.Kind.ToString(),
            ["slug"] = landlord.Slug.Value
        };

        if (landlord.Identity.RegistrationNumber is { Length: > 0 } registration)
        {
            metadata["registrationNumber"] = registration;
        }

        if (landlord.ProviderId is { } providerId)
        {
            metadata["providerId"] = providerId.ToString();
        }

        return metadata;
    }

    /// <summary>
    /// Asks Trust to vouch for a particular property.
    /// <para>
    /// A property-level claim is a narrower thing than a landlord-level one — it says "this particular
    /// home exists and is this landlord's to let", which is the claim that matters on a high-value let
    /// or one a member is taking sight-unseen from another country — and keeping the subjects distinct
    /// is what lets a verified landlord still have one property reviewed.
    /// </para>
    /// <para>
    /// <b>A kind of its own since 24 Dec 2026.</b> It was filed as an <c>Organization</c>, and Trust badges a
    /// member by the kind of check they passed, so a home would have made an organisation of its landlord.
    /// </para>
    /// <para>
    /// Only the landlord knows which of the papers they sent. One without a name goes to Trust without one,
    /// and Trust answers with what it needs.
    /// </para>
    /// </summary>
    public async Task<Result<HousingVerificationCase>> SubmitListingAsync(
        HousingListing listing,
        LandlordProfile landlord,
        SubmitHousingVerificationRequest sent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(landlord);
        ArgumentNullException.ThrowIfNull(sent);

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["listingTitle"] = listing.Title.Value,
            ["landlordId"] = listing.LandlordId.Value.ToString(),

            // Whose name the papers should carry.
            ["landlordName"] = landlord.Identity.VerifiableName,
            ["accommodationType"] = listing.AccommodationTypeKey,
            ["slug"] = listing.Slug.Value
        };

        // The neighbourhood, where there is one. A reviewer checking that a property exists needs
        // to know roughly where it is, and the neighbourhood is as precise as this module will put
        // in a payload — the address is disclosed to a viewer with a confirmed viewing, not to a
        // metadata bag.
        if (listing.Location.NeighborhoodName is { Length: > 0 } neighborhood)
        {
            metadata["neighborhood"] = neighborhood;
        }

        var request = new TrustVerificationSubmissionRequest
        {
            VerificationType = "HousingListing",
            SubmittedBy = landlord.OwnerUserId.Value,
            Subject = TrustVerificationSubject.For(
                TrustVerificationSubjectTypes.HousingListing, listing.Id.Value),
            Evidence = Evidence(sent, unnamed: null),
            SupportingNotes = sent.Notes,
            RequestedBy = HousingModuleMetadata.Name,
            CountryCode = listing.Location.CountryCode,
            Metadata = metadata
        };

        return await AskAsync(request.VerificationType, trust => SendAsync(trust, request, cancellationToken));
    }

    /// <summary>
    /// The papers, each named as what it is, or as <paramref name="unnamed"/> when nobody said. Trust refuses every
    /// kind that does not prove the claim, and reads one sent without a name as "Other", which none of these claims
    /// accepts.
    /// </summary>
    private static IReadOnlyList<TrustVerificationEvidence> Evidence(
        SubmitHousingVerificationRequest sent, string? unnamed) =>
    [
        .. (sent.Documents ?? []).Select(document => new TrustVerificationEvidence
        {
            MediaId = document.MediaId,
            DocumentType = string.IsNullOrWhiteSpace(document.DocumentType) ? unnamed : document.DocumentType
        }),
        .. (sent.EvidenceMediaIds ?? []).Select(mediaId => new TrustVerificationEvidence
        {
            MediaId = mediaId,
            DocumentType = unnamed
        })
    ];

    /// <summary>
    /// Sends the claim, with no correlation identifier. Trust already answers a repeated ask with the open
    /// case for the same subject. An identifier made from the profile or the property would find a decided
    /// case as well, so whoever was refused once could never be checked again.
    /// </summary>
    private async Task<Result<HousingVerificationCase>> SendAsync(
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
            return Result.Failure<HousingVerificationCase>(result.Error);
        }

        return Result.Success(new HousingVerificationCase
        {
            VerificationId = result.Value.VerificationId,
            IsAnswer = result.Value.IsAnswer,
            IsDuplicate = result.Value.IsDuplicate
        });
    }

    /// <summary>Asks Trust, and answers that it is unavailable when this deployment has none or it fails.</summary>
    private async Task<Result<HousingVerificationCase>> AskAsync(
        string verificationType, Func<ITrustVerificationSubmission, Task<Result<HousingVerificationCase>>> ask)
    {
        if (_submission is null)
        {
            return Result.Failure<HousingVerificationCase>(HousingErrors.VerificationUnavailable);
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

            return Result.Failure<HousingVerificationCase>(HousingErrors.VerificationUnavailable);
        }
#pragma warning restore CA1031
    }
}

/// <summary>The case that an ask is on (24 Dec 2026).</summary>
public sealed record HousingVerificationCase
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
