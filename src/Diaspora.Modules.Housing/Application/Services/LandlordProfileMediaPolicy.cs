using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.Housing.Application.Services;

/// <summary>Whoever may open a landlord's page sees its logo.</summary>
public sealed class LandlordProfileMediaPolicy : PageMediaPolicy
{
    private readonly ILandlordProfileRepository _landlords;
    private readonly HousingAuthorizationService _authorization;

    public LandlordProfileMediaPolicy(
        ILandlordProfileRepository landlords, HousingAuthorizationService authorization)
    {
        _landlords = landlords;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.LandlordProfile;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var landlord = await _landlords.GetForReadAsync(
            LandlordProfileId.From(request.OwnerId), cancellationToken);

        return landlord is not null
            && landlord.LogoMediaId == request.MediaId.Value
            && await _authorization.CanOpenAsync(landlord, cancellationToken);
    }
}
