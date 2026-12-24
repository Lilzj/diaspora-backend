using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Reservations;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>
/// Which files are on the page of a shop (23 Dec 2026). Whom the page opens for is asked over HTTP, in
/// <c>PagePicturesTests</c>.
/// </summary>
public sealed class SellerProfileMediaPolicyTests
{
    [Fact]
    public async Task The_logo_and_the_banner_of_a_shop_open_with_it()
    {
        var (logo, banner) = (Guid.NewGuid(), Guid.NewGuid());
        var seller = MarketplaceFixtures.Seller();
        seller.SetBranding(logo, banner, baseRevision: null).IsSuccess.Should().BeTrue();

        (await OpensAsync(seller, logo)).Should().BeTrue();
        (await OpensAsync(seller, banner)).Should().BeTrue();
        (await OpensAsync(seller, Guid.NewGuid())).Should().BeFalse("the shop does not show that one");
    }

    private static async Task<bool> OpensAsync(SellerProfile seller, Guid file)
    {
        var sellers = Substitute.For<ISellerProfileRepository>();
        sellers.GetForReadAsync(seller.Id, Arg.Any<CancellationToken>()).Returns(seller);

        var policy = new SellerProfileMediaPolicy(
            sellers,
            new MarketplaceAuthorizationService(
                Substitute.For<ICurrentUser>(),
                sellers,
                Substitute.For<IListingOfferRepository>(),
                Substitute.For<IListingReservationRepository>(),
                new FakeLeavingMembers()));

        return (await policy.EvaluateAsync(new MediaAccessRequest
        {
            Caller = null,
            MediaId = MediaId.From(file),
            OwnerType = policy.OwnerType,
            OwnerId = seller.Id.Value,
            Role = MediaReferenceRoles.Attachment,
            RequestedLevel = MediaAccessLevel.Read,
            UploadedBy = UserId.New()
        })).Allowed is true;
    }
}
