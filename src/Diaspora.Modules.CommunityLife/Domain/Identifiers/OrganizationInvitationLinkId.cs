using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Identifiers;

/// <summary>One private link that invites one person into an organization.</summary>
public sealed record OrganizationInvitationLinkId(Guid Value) : StronglyTypedId(Value)
{
    public static OrganizationInvitationLinkId New() => new(Guid.NewGuid());

    public static OrganizationInvitationLinkId From(Guid value) => new(value);
}
