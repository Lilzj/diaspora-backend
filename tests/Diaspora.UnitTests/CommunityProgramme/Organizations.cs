using Diaspora.Modules.CommunityLife.Integration;

namespace Diaspora.UnitTests.CommunityProgramme;

/// <summary>An organization as the other modules read it.</summary>
internal static class Organizations
{
    /// <summary>One in this state, null for a published one. A deleted one is not found.</summary>
    public static OrganizationSummary? Called(string? state) => state == "Deleted" ? null : new OrganizationSummary
    {
        OrganizationId = Guid.NewGuid(),
        Name = "Ashanti Association",
        Slug = "ashanti-association",
        OrganizationTypeKey = "cultural-association",
        CountryCode = "GB",
        IsVerified = false,
        MemberCount = 1,
        PublishedEventCount = 0,
        AcceptsMembership = true,
        EventsBlockedBy = state,
        AcceptsPayments = true,
        IsDiscoverable = true,
        IsPrivate = false,
        IsFeatured = false
    };
}
