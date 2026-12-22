using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.CommunityLife.Domain.Identifiers;

/// <summary>One owner's offer to hand an organization to one member.</summary>
public sealed record OrganizationOwnershipOfferId(Guid Value) : StronglyTypedId(Value)
{
    public static OrganizationOwnershipOfferId New() => new(Guid.NewGuid());

    public static OrganizationOwnershipOfferId From(Guid value) => new(value);
}
