using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Modules.Housing.Domain.Viewings;
using Diaspora.Modules.Media.Extensibility.Access;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.UnitTests.Common;
using Diaspora.UnitTests.Housing.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Housing;

/// <summary>
/// Which file is on the page of a landlord (23 Dec 2026). Whom the page opens for is asked over HTTP, in
/// <c>PagePicturesTests</c>.
/// </summary>
public sealed class LandlordProfileMediaPolicyTests
{
    [Fact]
    public async Task The_logo_of_a_landlord_opens_with_the_page()
    {
        var logo = Guid.NewGuid();
        var landlord = HousingFixtures.Landlord();
        landlord.SetLogo(logo);

        (await OpensAsync(landlord, logo)).Should().BeTrue();
        (await OpensAsync(landlord, Guid.NewGuid())).Should().BeFalse("the page does not show that one");
    }

    private static async Task<bool> OpensAsync(LandlordProfile landlord, Guid file)
    {
        var landlords = Substitute.For<ILandlordProfileRepository>();
        landlords.GetForReadAsync(landlord.Id, Arg.Any<CancellationToken>()).Returns(landlord);

        var policy = new LandlordProfileMediaPolicy(
            landlords,
            new HousingAuthorizationService(
                Substitute.For<ICurrentUser>(),
                landlords,
                Substitute.For<IHousingViewingRepository>(),
                Substitute.For<IHousingReservationRepository>(),
                new FakeLeavingMembers()));

        return (await policy.EvaluateAsync(new MediaAccessRequest
        {
            Caller = null,
            MediaId = MediaId.From(file),
            OwnerType = policy.OwnerType,
            OwnerId = landlord.Id.Value,
            Role = MediaReferenceRoles.Logo,
            RequestedLevel = MediaAccessLevel.Read,
            UploadedBy = UserId.New()
        })).Allowed is true;
    }
}
