using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Contracts.V1.Requests;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Errors;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Infrastructure.Trust;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Marketplace.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Diaspora.UnitTests.Marketplace;

/// <summary>
/// Somebody who sells as themselves is verified by a check on them as a person, for as long as one stands — 24 Dec 2026.
/// </summary>
public sealed class SellerIdentityCheckTests
{
    private static readonly StandingVerification First = Passed(MarketplaceFixtures.Now.AddMonths(-8));
    private static readonly StandingVerification Second = Passed(MarketplaceFixtures.Now.AddMonths(-1));

    private readonly ITrustVerificationSubmission _reviewers = Substitute.For<ITrustVerificationSubmission>();
    private readonly IMemberVerificationReader _passed = Substitute.For<IMemberVerificationReader>();

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Their passport says nothing about the company, which has to be read by somebody.</summary>
    [Fact]
    public async Task A_business_is_not_verified_by_the_identity_of_whoever_runs_it()
    {
        Stands(First);

        var asked = await AskAsync(MarketplaceFixtures.Seller(kind: SellerKind.Business));

        asked.Value.Standing.Should().BeNull();
        await _reviewers.Received(1).SubmitAsync(
            Arg.Is<TrustVerificationSubmissionRequest>(sent =>
                sent.VerificationType == "Business" && sent.SelfieMediaId == null),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Trust_that_does_not_answer_is_unavailable_and_nobody_is_verified()
    {
        _passed.FindStandingAsync(default, default!).ThrowsAsyncForAnyArgs(new TimeoutException());

        (await AskAsync(MarketplaceFixtures.Seller())).Error.Should().Be(MarketplaceErrors.VerificationUnavailable);
    }

    // ── When the check behind the badge has gone ─────────────────────────────────────────────

    [Theory]
    [InlineData(ListingVerificationState.Revoked)]
    [InlineData(ListingVerificationState.None)]
    public async Task The_badge_stays_while_another_check_stands(ListingVerificationState ended)
    {
        var seller = VerifiedBy(First);
        Stands(Second);

        await HearAsync(seller, First, ended);

        seller.TrustMark.State.Should().Be(ListingVerificationState.Verified);
        seller.TrustMark.VerificationId.Should().Be(Second.VerificationId, "it goes when that one is withdrawn");
    }

    /// <summary>
    /// The news of two checks comes in no fixed order. That of the second comes first here, while the page still rests on
    /// the other one, so nobody listens to it.
    /// </summary>
    [Fact]
    public async Task The_badge_goes_when_both_have_gone_whichever_is_heard_of_first()
    {
        var seller = VerifiedBy(First);
        Stands(null);

        await HearAsync(seller, Second, ListingVerificationState.Revoked);
        await HearAsync(seller, First, ListingVerificationState.Revoked);

        seller.TrustMark.State.Should().Be(ListingVerificationState.Revoked);
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private static StandingVerification Passed(DateTimeOffset at) =>
        new() { VerificationId = Guid.NewGuid(), VerificationType = "Identity", ApprovedAt = at };

    private void Stands(StandingVerification? check) =>
        _passed.FindStandingAsync(Arg.Any<Guid>(), "Identity", Arg.Any<CancellationToken>()).Returns(check);

    private static SellerProfile VerifiedBy(StandingVerification check)
    {
        var seller = MarketplaceFixtures.Seller();
        seller.ApplyStandingVerification(
            check.VerificationId, check.VerificationType, check.ApprovedAt, MarketplaceFixtures.Now);

        return seller;
    }

    private MarketplaceTrustVerificationProvider Trust() =>
        new(NullLogger<MarketplaceTrustVerificationProvider>.Instance, _reviewers, _passed);

    private Task<Result<MarketplaceVerificationCase>> AskAsync(SellerProfile seller)
    {
        _reviewers.SubmitAsync(default!).ReturnsForAnyArgs(Result.Success(new TrustVerificationSubmissionResult
        {
            VerificationId = Guid.NewGuid(),
            Status = "Pending",
            IsDuplicate = false,
            SubmittedAt = MarketplaceFixtures.Now
        }));

        return Trust().SubmitSellerAsync(
            seller,
            seller.OwnerUserId,
            new SubmitVerificationRequest { EvidenceMediaIds = [Guid.NewGuid()], SelfieMediaId = Guid.NewGuid() });
    }

    /// <summary>Delivers the end of one check. The seller is found by it only while their page names it.</summary>
    private Task HearAsync(SellerProfile seller, StandingVerification check, ListingVerificationState ended)
    {
        var sellers = Substitute.For<ISellerProfileRepository>();
        sellers.GetByVerificationIdAsync(seller.TrustMark.VerificationId!.Value, Arg.Any<CancellationToken>())
            .Returns(seller);

        return new TrustOutcomeApplier(
                sellers,
                Substitute.For<IMarketplaceListingRepository>(),
                Trust(),
                Substitute.For<IUnitOfWork>(),
                NullLogger<TrustOutcomeApplier>.Instance)
            .ApplyAsync(check.VerificationId, ended, badge: null, "It was altered.", MarketplaceFixtures.Now);
    }
}
