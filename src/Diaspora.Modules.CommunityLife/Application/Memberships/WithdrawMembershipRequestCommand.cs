using Diaspora.Application.Abstractions;

namespace Diaspora.Modules.CommunityLife.Application.Memberships;

/// <summary>The caller takes back a request to join that has not been answered yet.</summary>
[RequireAuthentication(
    "Taking back the caller's own request. Nobody needs a permission to stop asking for " +
    "something.")]
[Auditable]
public sealed record WithdrawMembershipRequestCommand : ICommand
{
    public required Guid OrganizationId { get; init; }
}
