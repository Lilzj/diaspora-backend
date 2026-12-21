using Diaspora.Application.Identity.Abstractions;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Services;
using Diaspora.Persistence.Identity;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Infrastructure;

/// <summary>
/// Who the member port says a member is — 21 Dec 2026. A member waiting to be deleted is not served as
/// a person: the account disappears when the deletion is asked for, so no name, no photo, and nobody can
/// open a conversation with them. A member already erased is served, as "Deleted member" and nothing
/// more, so what they wrote that others kept still says who wrote it.
/// </summary>
public sealed class MemberProfileServiceTests
{
    [Fact]
    public async Task A_member_waiting_to_be_deleted_is_left_out()
    {
        var staying = IdentityTestData.LimitedAccessUser();
        var leaving = IdentityTestData.LimitedAccessUser();
        leaving.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));

        var resolved = await Service(staying, leaving).ResolveAsync([staying.Id, leaving.Id]);

        resolved.Keys.Should().Equal(staying.Id.Value);
        resolved[staying.Id.Value].DisplayName.Should().Be("Amara Okafor");
        resolved[staying.Id.Value].IsErased.Should().BeFalse();
    }

    [Fact]
    public async Task Signing_in_again_brings_the_member_back()
    {
        var member = IdentityTestData.LimitedAccessUser();
        member.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));
        member.CancelDeletion();

        (await Service(member).ResolveAsync([member.Id])).Should().ContainKey(member.Id.Value);
    }

    /// <summary>
    /// The photo is left out by the service, not merely missing: the resolver here hands an address back
    /// for anything at all, so a service that asked it about an erased member would serve one.
    /// </summary>
    [Fact]
    public async Task An_erased_member_is_named_Deleted_member_with_no_photo_and_says_so()
    {
        var other = IdentityTestData.VerifiedUser();
        var erased = IdentityTestData.VerifiedUser();
        erased.Anonymize(IdentityPrivacy.TombstoneNumber(1), IdentityPrivacy.TombstoneName(), IdentityTestData.Now)
            .IsSuccess.Should().BeTrue();

        var avatars = Substitute.For<IAvatarUrlResolver>();
        avatars.Resolve(Arg.Any<string?>()).Returns("https://media.diaspora.test/any.jpg");

        var resolved = await Service(avatars, other, erased).ResolveAsync([other.Id, erased.Id]);

        resolved.Should().ContainKey(erased.Id.Value, "an erased member is somebody who was here");

        var profile = resolved[erased.Id.Value];
        profile.DisplayName.Should().Be("Deleted member").And.Be(MemberProfile.ErasedDisplayName);
        profile.IsErased.Should().BeTrue();
        profile.AvatarUrl.Should().BeNull();
        profile.IsVerified.Should().BeFalse();
        profile.CountryOfResidence.Should().BeNull("the anonymised account still holds a country, and it is not for anybody");

        resolved[other.Id.Value].IsErased.Should().BeFalse();
        resolved[other.Id.Value].AvatarUrl.Should().NotBeNull("a member who is not erased is served as before");
    }

    [Fact]
    public async Task An_identifier_that_names_nobody_is_still_absent()
    {
        var member = IdentityTestData.LimitedAccessUser();

        var resolved = await Service(member).ResolveAsync([member.Id, Diaspora.SharedKernel.Identity.UserId.New()]);

        resolved.Keys.Should().Equal(member.Id.Value);
    }

    private static MemberProfileService Service(params User[] users) => Service(null, users);

    private static MemberProfileService Service(IAvatarUrlResolver? avatars, params User[] users)
    {
        var accounts = Substitute.For<IErasedAccounts>();
        accounts.GetByIdsIncludingErasedAsync(default!, default).ReturnsForAnyArgs(users);

        return new MemberProfileService(accounts, avatars);
    }
}
