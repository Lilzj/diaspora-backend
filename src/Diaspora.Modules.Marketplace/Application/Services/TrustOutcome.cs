using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;

namespace Diaspora.Modules.Marketplace.Application.Services;

/// <summary>What Trust answered about one check, in this module's words (24 Dec 2026).</summary>
public sealed record TrustOutcome
{
    /// <summary>Trust's case.</summary>
    public required Guid VerificationId { get; init; }

    /// <summary>The page it was about, or another module's. Null for a check on a person, and before 24 Dec 2026.</summary>
    public Guid? SubjectId { get; init; }

    /// <summary>Who asked. On a check on a person, that person.</summary>
    public required Guid MemberUserId { get; init; }

    /// <summary>Trust's name for the kind of check.</summary>
    public required string VerificationType { get; init; }

    public required ListingVerificationState State { get; init; }

    /// <summary>Trust's own words, for whoever asked.</summary>
    public string? Reason { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    /// <summary>Whether the whole of it was approved. Part of a claim gives nothing.</summary>
    public bool IsApproval => State == ListingVerificationState.Verified;

    /// <summary>Whether it is about the name on a page, and not about who is behind it (24 Dec 2026).</summary>
    public bool IsAboutAName => VerificationType == MarketplaceTrustVerificationProvider.PageName;
}
