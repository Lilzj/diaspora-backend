using Diaspora.Contracts.Trust.V1.Submission;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Contracts.V1.Requests;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Infrastructure.Trust;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>
/// Somebody who lets as themselves is verified by a check on them as a person, for as long as one stands — 24 Dec 2026.
/// </summary>
public sealed class LandlordIdentityCheckTests
{
    private static readonly StandingVerification First = Passed(HousingFixtures.Now.AddMonths(-8));
    private static readonly StandingVerification Second = Passed(HousingFixtures.Now.AddMonths(-1));

    private readonly ITrustVerificationSubmission _reviewers = Substitute.For<ITrustVerificationSubmission>();
    private readonly IMemberVerificationReader _passed = Substitute.For<IMemberVerificationReader>();

    // ── Asking ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Their passport says nothing about the company, which has to be read by somebody.</summary>
    [Fact]
    public async Task A_business_is_not_verified_by_the_identity_of_whoever_runs_it()
    {
        Stands(First);

        var asked = await AskAsync(HousingFixtures.Landlord(LandlordKind.EstateAgent));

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

        (await AskAsync(HousingFixtures.Landlord())).Error.Should().Be(HousingErrors.VerificationUnavailable);
    }

    // ── When the check behind the badge has gone ─────────────────────────────────────────────

    [Theory]
    [InlineData(HousingVerificationState.Revoked)]
    [InlineData(HousingVerificationState.Unverified)]
    public async Task The_badge_stays_while_another_check_stands(HousingVerificationState ended)
    {
        var landlord = VerifiedBy(First);
        Stands(Second);

        await HearAsync(landlord, First, ended);

        landlord.TrustMark.State.Should().Be(HousingVerificationState.Verified);
        landlord.TrustMark.VerificationId.Should().Be(Second.VerificationId, "it goes when that one is withdrawn");
    }

    /// <summary>
    /// The news of two checks comes in no fixed order. That of the second comes first here, while the page still rests on
    /// the other one, so nobody listens to it.
    /// </summary>
    [Fact]
    public async Task The_badge_goes_when_both_have_gone_whichever_is_heard_of_first()
    {
        var landlord = VerifiedBy(First);
        Stands(null);

        await HearAsync(landlord, Second, HousingVerificationState.Revoked);
        await HearAsync(landlord, First, HousingVerificationState.Revoked);

        landlord.TrustMark.State.Should().Be(HousingVerificationState.Revoked);
    }

    // ── The harness ──────────────────────────────────────────────────────────────────────────

    private static StandingVerification Passed(DateTimeOffset at) =>
        new() { VerificationId = Guid.NewGuid(), VerificationType = "Identity", ApprovedAt = at };

    private void Stands(StandingVerification? check) =>
        _passed.FindStandingAsync(Arg.Any<Guid>(), "Identity", Arg.Any<CancellationToken>()).Returns(check);

    private static LandlordProfile VerifiedBy(StandingVerification check)
    {
        var landlord = HousingFixtures.Landlord();
        landlord.ApplyStandingVerification(
            check.VerificationId, check.VerificationType, check.ApprovedAt, HousingFixtures.Now);

        return landlord;
    }

    private HousingTrustVerificationProvider Trust() =>
        new(NullLogger<HousingTrustVerificationProvider>.Instance, _reviewers, _passed);

    private Task<Result<HousingVerificationCase>> AskAsync(LandlordProfile landlord)
    {
        _reviewers.SubmitAsync(default!).ReturnsForAnyArgs(Result.Success(new TrustVerificationSubmissionResult
        {
            VerificationId = Guid.NewGuid(),
            Status = "Pending",
            IsDuplicate = false,
            SubmittedAt = HousingFixtures.Now
        }));

        return Trust().SubmitLandlordAsync(
            landlord,
            landlord.OwnerUserId,
            new SubmitHousingVerificationRequest
            {
                EvidenceMediaIds = [Guid.NewGuid()],
                SelfieMediaId = Guid.NewGuid()
            });
    }

    /// <summary>Delivers the end of one check. The landlord is found by it only while their page names it.</summary>
    private Task HearAsync(LandlordProfile landlord, StandingVerification check, HousingVerificationState ended)
    {
        var landlords = Substitute.For<ILandlordProfileRepository>();
        landlords.GetByVerificationIdAsync(landlord.TrustMark.VerificationId!.Value, Arg.Any<CancellationToken>())
            .Returns(landlord);

        return new TrustOutcomeApplier(
                landlords,
                Substitute.For<IHousingListingRepository>(),
                Trust(),
                Substitute.For<IUnitOfWork>(),
                NullLogger<TrustOutcomeApplier>.Instance)
            .ApplyAsync(
                check.VerificationId, ended, badge: null, "It was altered.", HousingFixtures.Now, CancellationToken.None);
    }
}
