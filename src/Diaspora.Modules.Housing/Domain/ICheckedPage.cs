using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.ValueObjects;

namespace Diaspora.Modules.Housing.Domain;

/// <summary>
/// What Trust can check in this module: a landlord or a property (24 Dec 2026). Both keep the same mark by the same rules.
/// </summary>
public interface ICheckedPage
{
    HousingTrustMark TrustMark { get; }

    /// <summary>Shows the badge of a check that stands, whichever one there was news of.</summary>
    void ApplyStandingVerification(Guid verificationId, string badge, DateTimeOffset approvedAt, DateTimeOffset now);

    /// <summary>Records what became of a check that leaves the page without a badge.</summary>
    void ApplyVerificationOutcome(
        HousingVerificationState state, Guid? verificationId, string? badge, string? reason, DateTimeOffset decidedAt);
}
