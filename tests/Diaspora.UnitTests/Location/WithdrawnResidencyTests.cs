using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Location.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Location.Application.EventHandlers;
using Diaspora.Modules.Location.Application.Services;
using Diaspora.Modules.Location.Domain.Residency;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Location;

/// <summary>
/// What becomes of a proven residency when a check on it is withdrawn — 24 Dec 2026. Somebody may have proved it twice,
/// and the row that says so names one check.
/// </summary>
public sealed class WithdrawnResidencyTests
{
    private static readonly DateTimeOffset Proved = new(2026, 6, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Withdrawn = Proved.AddMonths(6);
    private static readonly UserId Member = UserId.From(Guid.NewGuid());
    private static readonly CountryCode Mauritius = CountryCode.TryCreate("MU").Value;
    private static readonly Guid First = Guid.NewGuid();

    private static readonly StandingVerification Second = new()
    {
        VerificationId = Guid.NewGuid(),
        VerificationType = "Country",
        ApprovedAt = Proved.AddMonths(1),
        ExpiresAt = Proved.AddYears(2)
    };

    private readonly VerifiedResidency _residency = VerifiedResidency.For(Member, Mauritius);

    public WithdrawnResidencyTests() =>
        _residency.Apply(ResidencyVerificationState.Verified, First, Proved, Proved, Proved.AddYears(1));

    [Fact]
    public async Task It_rests_on_the_other_check_when_one_stands()
    {
        await HearAsync(First, Withdrawn, restsOn: Second);

        _residency.State.Should().Be(ResidencyVerificationState.Verified);
        _residency.VerificationId.Should().Be(Second.VerificationId, "it goes when that one is withdrawn");
        _residency.ExpiresAt.Should().Be(Second.ExpiresAt, "it lasts as long as that one does");
        _residency.Reason.Should().BeNull();
    }

    [Fact]
    public async Task It_ends_when_no_other_stands()
    {
        await HearAsync(First, Withdrawn, restsOn: null);

        _residency.State.Should().Be(ResidencyVerificationState.Revoked);
        _residency.Reason.Should().Be("The bill was altered.");
    }

    /// <summary>The events of two checks arrive in no fixed order, and one says what stood when it was written.</summary>
    [Fact]
    public async Task What_stood_then_does_not_bring_it_back_when_that_one_has_gone_since()
    {
        await HearAsync(Second.VerificationId, Withdrawn.AddMinutes(5), restsOn: null);
        await HearAsync(First, Withdrawn, restsOn: Second);

        _residency.State.Should().Be(ResidencyVerificationState.Revoked);
    }

    private Task HearAsync(Guid verification, DateTimeOffset at, StandingVerification? restsOn)
    {
        var residencies = Substitute.For<IVerifiedResidencyRepository>();
        residencies.GetAsync(Member, Mauritius, Arg.Any<CancellationToken>()).Returns(_residency);
        residencies.ListByUserAsync(Member, Arg.Any<CancellationToken>()).Returns([_residency]);

        return new VerificationRevokedProjectionHandler(
                new ResidencyProjector(residencies),
                residencies,
                Substitute.For<IUnitOfWork>(),
                new FakeClock(at),
                NullLogger<VerificationRevokedProjectionHandler>.Instance)
            .Handle(
                new IntegrationEventNotification<VerificationRevokedIntegrationEvent>(
                    new VerificationRevokedIntegrationEvent
                    {
                        VerificationId = verification,
                        UserId = Member.Value,
                        VerificationType = "Country",
                        TargetCountry = "MU",
                        Reason = "The bill was altered.",
                        RevokedAt = at,
                        ResidencyRestsOn = restsOn
                    }),
                CancellationToken.None);
    }
}
