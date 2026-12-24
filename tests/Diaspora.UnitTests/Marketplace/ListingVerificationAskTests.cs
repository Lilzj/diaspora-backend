using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Marketplace.Application.Listings;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Reservations;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>
/// Which listings Trust is asked about — 22 Dec 2026. A case Trust opens goes to a reviewer, so an ask Marketplace is
/// going to refuse has to be refused before that.
/// </summary>
public sealed class ListingVerificationAskTests
{
    private readonly SellerProfile _seller = MarketplaceFixtures.Seller(kind: SellerKind.Business);
    private readonly ITrustVerificationSubmission _trust = Substitute.For<ITrustVerificationSubmission>();

    [Fact]
    public async Task A_listing_on_sale_is_sent_to_trust()
    {
        var listing = MarketplaceFixtures.ActiveListing(_seller.Id);

        (await AskAsync(listing)).IsSuccess.Should().BeTrue();

        listing.TrustMark.State.Should().Be(ListingVerificationState.Pending);
        await _trust.ReceivedWithAnyArgs(1).SubmitAsync(default!);
    }

    [Fact]
    public async Task A_draft_is_refused_and_no_reviewer_is_sent_it()
    {
        var draft = MarketplaceFixtures.PublishableListing(_seller.Id);

        (await AskAsync(draft)).Error.Should().Be(MarketplaceErrors.ListingNotPublished);

        await _trust.DidNotReceiveWithAnyArgs().SubmitAsync(default!);
    }

    private async Task<Result> AskAsync(MarketplaceListing listing)
    {
        _trust.SubmitAsync(default!).ReturnsForAnyArgs(Result.Success(new TrustVerificationSubmissionResult
        {
            VerificationId = Guid.NewGuid(),
            Status = "Pending",
            IsDuplicate = false,
            SubmittedAt = MarketplaceFixtures.Now
        }));

        var owner = Substitute.For<ICurrentUser>();
        owner.UserId.Returns(_seller.OwnerUserId);

        var sellers = Substitute.For<ISellerProfileRepository>();
        sellers.GetAsync(_seller.Id, Arg.Any<CancellationToken>()).Returns(_seller);

        var listings = Substitute.For<IMarketplaceListingRepository>();
        listings.GetAsync(listing.Id, Arg.Any<CancellationToken>()).Returns(listing);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(MarketplaceFixtures.Now);

        return await new SubmitListingVerificationCommandHandler(
                listings,
                Substitute.For<IUnitOfWork>(),
                new MarketplaceAuthorizationService(
                    owner,
                    sellers,
                    Substitute.For<IListingOfferRepository>(),
                    Substitute.For<IListingReservationRepository>(),
                    new FakeLeavingMembers()),
                new MarketplaceTrustVerificationProvider(
                    NullLogger<MarketplaceTrustVerificationProvider>.Instance, _trust),
                clock)
            .Handle(new SubmitListingVerificationCommand { ListingId = listing.Id.Value }, CancellationToken.None);
    }
}
