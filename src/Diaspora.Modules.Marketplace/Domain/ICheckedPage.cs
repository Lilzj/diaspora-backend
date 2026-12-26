using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Marketplace.Domain;

/// <summary>
/// What Trust can check in this module: a seller or a listing (24 Dec 2026). Both keep the same mark by the same rules.
/// </summary>
public interface ICheckedPage
{
    ListingTrustMark TrustMark { get; }

    /// <summary>Shows the badge of a check that stands, whichever one there was news of.</summary>
    void ApplyStandingVerification(Guid verificationId, string badge, DateTimeOffset approvedAt, DateTimeOffset now);

    /// <summary>Records what became of a check that leaves the page without a badge.</summary>
    Result ApplyVerificationDecision(
        ListingVerificationState state, Guid? verificationId, string? badge, string? reason, DateTimeOffset decidedAt);
}
