using Diaspora.Application.Abstractions;

namespace Diaspora.Modules.CommunityLife.Application.Ownership;

/// <summary>
/// The member who was asked takes the organization over.
/// <para>
/// <b>It takes what creating one takes.</b> An owner who may not run an organization could not hand it on
/// either, and nobody else there could do it for them.
/// </para>
/// </summary>
[RequirePermission(CommunityLifePermissions.OrganizationCreate)]
[Auditable]
public sealed record AcceptOwnershipCommand : ICommand
{
    public required Guid OrganizationId { get; init; }

    public required Guid OfferId { get; init; }
}
