using Diaspora.Application.Abstractions;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>An owner takes back an offer nobody has answered.</summary>
[RequireAuthentication(
    "The handler asks for the organization's owner. Taking an offer back gives nobody anything, so an " +
    "owner whose verification has lapsed can still do it.")]
[Auditable]
public sealed record WithdrawOwnershipOfferCommand : ICommand
{
    public required Guid OrganizationId { get; init; }

    public required Guid OfferId { get; init; }
}
