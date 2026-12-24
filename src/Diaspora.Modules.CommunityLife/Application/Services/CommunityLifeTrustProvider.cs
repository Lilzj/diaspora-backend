using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.CommunityLife.Application.Services;

/// <summary>
/// The one class in B12 that talks to Trust.
/// <para>
/// <b>It reaches Trust through the published <c>ITrustVerificationSubmission</c> contract in
/// <c>Diaspora.Contracts</c>, and holds no reference to the Trust module.</b> That is B3.0.2's whole
/// point, and an architecture test asserts it.
/// </para>
/// <para>
/// <b>What it may do is ask, and read which check stands (24 Dec 2026).</b> Approval, rejection, revocation, badge
/// assignment and outcome publication are Trust's alone — which is why asking returns a case identifier rather than a
/// decision, and why nothing in this file can set a <c>CommunityLifeTrustMark</c> to verified. Beside it, it says
/// whether the ask answered a reviewer who had wanted more, or repeated one that is still open.
/// </para>
/// <para>
/// <b>Why a verified organization matters.</b> A badge on a church, a mosque or a charity is the
/// claim a member relies on before handing over a collection or bringing their children somewhere.
/// The subject is the organization rather than the member who created it, so two bodies run by one
/// person stay distinguishable — exactly the gap B3.0.2's subject model closed.
/// </para>
/// <para>
/// <b>The dependency is optional by design.</b> A deployment that does not load Trust has no
/// verification engine at all, so the contract is injected nullable and a missing implementation
/// degrades to "unavailable" rather than throwing. B7, B9, B10 and B11 do exactly the same.
/// </para>
/// </summary>
public sealed class CommunityLifeTrustProvider
{
    private readonly ITrustVerificationSubmission? _submission;
    private readonly IMemberVerificationReader? _verifications;
    private readonly ILogger<CommunityLifeTrustProvider> _logger;

    public CommunityLifeTrustProvider(
        ILogger<CommunityLifeTrustProvider> logger,
        ITrustVerificationSubmission? submission = null,
        IMemberVerificationReader? verifications = null)
    {
        _submission = submission;
        _verifications = verifications;
        _logger = logger;
    }

    /// <summary>Whether this deployment has a verification engine at all.</summary>
    public bool IsAvailable => _submission is not null;

    /// <summary>
    /// The approved check on this organization, or null when none stands (24 Dec 2026). For a badge that is there
    /// already. It answers nobody who asks for one, because an organization may have changed since it was checked.
    /// </summary>
    public async Task<StandingVerification?> FindStandingAsync(
        Organization organization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);

        return _verifications is null
            ? null
            : await _verifications.FindStandingOnPageAsync(organization.Id.Value, cancellationToken);
    }

    /// <summary>
    /// Asks Trust to verify an organization.
    /// <para>
    /// Submitted as an organization claim against the organization's own identifier, with the legal name
    /// and registration number in the opaque metadata bag where Trust displays them to a reviewer
    /// and never parses them. The moment Trust interpreted a key there it would have learned what an
    /// organization is, and the next vertical would need a Trust change.
    /// </para>
    /// <para>
    /// There is no correlation identifier. Trust already answers a repeated ask with the open case for the
    /// same organization, and an identifier made from the organization would find a decided case as well, so
    /// one that was refused could never be checked again.
    /// </para>
    /// </summary>
    public async Task<Result<(Guid VerificationId, bool IsAnswer, bool IsDuplicate)>> SubmitAsync(
        Organization organization,
        UserId requestedBy,
        IReadOnlyList<Guid> evidenceMediaIds,
        string? legalName,
        string? registrationNumber,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(organization);
        ArgumentNullException.ThrowIfNull(requestedBy);
        ArgumentNullException.ThrowIfNull(evidenceMediaIds);

        if (_submission is null)
        {
            _logger.LogWarning(
                "Verification requested for organization {OrganizationId} but no Trust engine is loaded.",
                organization.Id.Value);

            return Result.Failure<(Guid, bool, bool)>(CommunityLifeErrors.VerificationUnavailable);
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["organizationTypeKey"] = organization.OrganizationTypeKey,
            ["countryCode"] = organization.Location.CountryCode,
            ["memberCount"] = organization.Statistics.MemberCount.ToString(
                System.Globalization.CultureInfo.InvariantCulture)
        };

        if (!string.IsNullOrWhiteSpace(legalName))
        {
            metadata["legalName"] = legalName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(registrationNumber))
        {
            metadata["registrationNumber"] = registrationNumber.Trim();
        }

        metadata["organizationName"] = organization.Name.Value;
        metadata["slug"] = organization.Slug.Value;

        var request = new TrustVerificationSubmissionRequest
        {
            VerificationType = "Organization",
            SubmittedBy = requestedBy.Value,
            Subject = TrustVerificationSubject.For(
                TrustVerificationSubjectTypes.Organization, organization.Id.Value),

            // Named as the kind of document that proves an organization. Trust refuses every other kind,
            // and reads one sent without a name as "Other", which this claim does not accept.
            Evidence =
            [
                .. evidenceMediaIds
                    .Where(id => id != Guid.Empty)
                    .Select(id => TrustVerificationEvidence.Document(id, "OrganizationDocument"))
            ],
            SupportingNotes = notes,
            RequestedBy = CommunityLifeModuleMetadata.Name,
            CountryCode = organization.Location.CountryCode,
            Metadata = metadata
        };

        try
        {
            var result = await _submission.SubmitAsync(request, cancellationToken);

            if (result.IsFailure)
            {
                _logger.LogWarning(
                    "Trust refused a verification claim for organization {OrganizationId}: {Error}.",
                    organization.Id.Value,
                    result.Error.Description);

                // Trust's own refusal reason is passed through unchanged. Replacing it with a
                // generic message would leave the claimant unable to fix what was wrong.
                return Result.Failure<(Guid, bool, bool)>(result.Error);
            }

            return Result.Success(
                (result.Value.VerificationId, result.Value.IsAnswer, result.Value.IsDuplicate));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // A Trust outage must not throw out of a publish path.
        catch (Exception exception)
        {
            _logger.LogError(
                exception,
                "Submitting organization {OrganizationId} for verification failed.",
                organization.Id.Value);

            return Result.Failure<(Guid, bool, bool)>(CommunityLifeErrors.VerificationUnavailable);
        }
#pragma warning restore CA1031
    }
}
