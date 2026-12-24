using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Media.Extensibility.Access;

namespace Diaspora.Modules.Marketplace.Application.Services;

/// <summary>Whoever may open a shop sees its logo and its banner.</summary>
public sealed class SellerProfileMediaPolicy : PageMediaPolicy
{
    private readonly ISellerProfileRepository _sellers;
    private readonly MarketplaceAuthorizationService _authorization;

    public SellerProfileMediaPolicy(
        ISellerProfileRepository sellers, MarketplaceAuthorizationService authorization)
    {
        _sellers = sellers;
        _authorization = authorization;
    }

    public override MediaOwnerType OwnerType => MediaOwnerType.SellerProfile;

    protected override async Task<bool> IsShownToCallerAsync(
        MediaAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var mediaId = request.MediaId.Value;
        var seller = await _sellers.GetForReadAsync(SellerProfileId.From(request.OwnerId), cancellationToken);

        return seller is not null
            && (seller.LogoMediaId == mediaId || seller.BannerMediaId == mediaId)
            && await _authorization.CanOpenAsync(seller, cancellationToken);
    }
}
