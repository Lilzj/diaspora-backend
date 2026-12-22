using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Contracts.V1.Requests;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>The member who was asked says no.</summary>
[RequireAuthentication(
    "Answering an offer made to the caller. Nobody needs a permission to turn something down.")]
[Auditable]
public sealed record DeclineOwnershipCommand : ICommand
{
    public required Guid OrganizationId { get; init; }

    public required Guid OfferId { get; init; }

    public required DeclineOwnershipRequest Request { get; init; }
}
