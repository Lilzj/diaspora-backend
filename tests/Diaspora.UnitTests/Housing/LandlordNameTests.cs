using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Errors;
using Diaspora.Modules.Housing.Domain.Events;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>The name on a landlord's page, and the badge beside it — 24 Dec 2026.</summary>
public sealed class LandlordNameTests
{
    private static readonly DateTimeOffset Approved = HousingFixtures.Now.AddDays(2);
    private static readonly DateTimeOffset Renamed = HousingFixtures.Now.AddDays(9);

    /// <summary>Only a business says there what it is registered as.</summary>
    [Theory]
    [InlineData(LandlordKind.Individual, "Rose Hill Ltd", "Rose Hill Lettings")]
    [InlineData(LandlordKind.EstateAgent, "Rose Hill Ltd", "Rose Hill Lettings (Rose Hill Ltd)")]
    [InlineData(LandlordKind.EstateAgent, null, "Rose Hill Lettings")]
    public void A_reader_sees(LandlordKind kind, string? registeredName, string shown) =>
        Named("Rose Hill Lettings", kind, registeredName).ShownName.Should().Be(shown);

    [Fact]
    public void A_new_name_takes_the_badge_off_and_says_so()
    {
        var landlord = Verified(LandlordKind.Individual);
        var check = landlord.TrustMark.VerificationId;

        Update(landlord, Named("Quayside Homes"));

        landlord.TrustMark.Should().Be(HousingTrustMark.FromOutcome(
            HousingVerificationState.Unverified, check, badge: null, Approved, reason: null));
        var told = landlord.DomainEvents.OfType<HousingVerificationChangedDomainEvent>().Last();
        told.CurrentState.Should().Be(HousingVerificationState.Unverified);
        told.ChangedAt.Should().Be(Renamed, "that is when a reader stops seeing it");
    }

    [Fact]
    public void A_name_that_somebody_has_read_keeps_it()
    {
        var landlord = Verified(LandlordKind.Individual);

        Update(landlord, Named("Quayside Homes"), isNameRead: true);

        landlord.IsVerified.Should().BeTrue();
    }

    [Theory]
    [InlineData(LandlordKind.Individual, true)]
    [InlineData(LandlordKind.EstateAgent, false)]
    public void A_new_registered_name_counts_where_a_reader_sees_it(LandlordKind kind, bool keepsTheBadge)
    {
        var landlord = Verified(kind);

        Update(landlord, Named("Rose Hill Lettings", kind, "Quayside Ltd"));

        landlord.IsVerified.Should().Be(keepsTheBadge);
    }

    /// <summary>An edit that was opened before the badge came or went would be saved beside what nobody has seen it with.</summary>
    [Fact]
    public void The_revision_moves_with_the_badge()
    {
        var landlord = HousingFixtures.Landlord();
        var opened = landlord.Revision;

        landlord.ApplyStandingVerification(Guid.NewGuid(), "Identity", Approved, Approved);

        landlord.Update(opened, Renamed, Named("Quayside Homes")).Error.Should().Be(HousingErrors.RevisionConflict);
        var withBadge = landlord.Revision;

        landlord.ApplyNameCheck(HousingVerificationState.Revoked, Guid.NewGuid(), null, Renamed, Renamed);

        landlord.Revision.Should().BeGreaterThan(withBadge);
    }

    /// <summary>Whoever is behind the page has to have been checked too.</summary>
    [Fact]
    public void A_name_alone_never_gives_a_badge() =>
        HousingFixtures.Landlord()
            .Invoking(landlord => landlord.ApplyNameCheck(
                HousingVerificationState.Verified, Guid.NewGuid(), null, Approved, Approved))
            .Should().Throw<ArgumentOutOfRangeException>();

    private static LandlordIdentity Named(
        string name, LandlordKind kind = LandlordKind.Individual, string? registeredName = null) =>
        LandlordIdentity.Create(name, kind, registeredName).Value;

    private static LandlordProfile Verified(LandlordKind kind)
    {
        var landlord = HousingFixtures.Landlord(kind);
        landlord.ApplyStandingVerification(Guid.NewGuid(), "Identity", Approved, Approved);

        return landlord;
    }

    private static void Update(LandlordProfile landlord, LandlordIdentity identity, bool isNameRead = false) =>
        landlord.Update(baseRevision: null, Renamed, identity, isNameRead: isNameRead).IsSuccess.Should().BeTrue();
}
