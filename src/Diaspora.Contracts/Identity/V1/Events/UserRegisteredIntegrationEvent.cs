using Diaspora.Contracts.Events;

namespace Diaspora.Contracts.Identity.V1.Events;

/// <summary>
/// Published when a Diaspora account is created. Other modules use this to seed their
/// own read models; they must not query Identity's tables directly.
/// </summary>
public sealed record UserRegisteredIntegrationEvent : IntegrationEvent
{
    public required Guid UserId { get; init; }

    public required string FullName { get; init; }

    public required string Nationality { get; init; }

    public required string CountryOfResidence { get; init; }

    public required string PreferredLanguage { get; init; }

    /// <summary>
    /// The referral code the member registered with, as given. Null without one, and on every
    /// event published before referrals were attributed. Additive.
    /// </summary>
    public string? ReferralCode { get; init; }

    /// <summary>
    /// What the member answered at sign-up when asked whether they want news by email. Null when they were not
    /// asked, and on every event published before the question existed: no answer is not a no. Additive.
    /// </summary>
    public bool? AllowsMarketing { get; init; }
}
