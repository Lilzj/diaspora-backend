using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Responses;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>
/// The offer the caller has to know about: the one waiting for their answer, or, for an owner, the last
/// one made and what came of it. Null when there is neither.
/// </summary>
[RequireAuthentication(
    "Who may read an offer is a fact about the offer: an owner of the organization, and the member who " +
    "was asked. Everybody else is told that there is none.")]
public sealed record GetOwnershipOfferQuery : IQuery<OwnershipOfferResponse?>
{
    public required Guid OrganizationId { get; init; }
}
