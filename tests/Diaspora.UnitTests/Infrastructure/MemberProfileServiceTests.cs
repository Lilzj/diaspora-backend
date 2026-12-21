using Diaspora.Domain.Identity.Repositories;
using Diaspora.Domain.Identity.Users;
using Diaspora.Infrastructure.Services;
using Diaspora.UnitTests.Identity.TestData;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Infrastructure;

/// <summary>
/// A member waiting to be deleted is not served as a person — 21 Dec 2026. The account disappears
/// when the deletion is asked for: no name, no photo, and nobody can open a conversation with them.
/// </summary>
public sealed class MemberProfileServiceTests
{
    [Fact]
    public async Task A_member_waiting_to_be_deleted_is_left_out_as_an_erased_one_is()
    {
        var staying = IdentityTestData.LimitedAccessUser();
        var leaving = IdentityTestData.LimitedAccessUser();
        leaving.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));

        var users = Substitute.For<IUserRepository>();
        users.GetByIdsAsync(default!, default).ReturnsForAnyArgs(new List<User> { staying, leaving });

        var resolved = await new MemberProfileService(users).ResolveAsync([staying.Id, leaving.Id]);

        resolved.Keys.Should().Equal(staying.Id.Value);
        resolved[staying.Id.Value].DisplayName.Should().Be("Amara Okafor");
    }

    [Fact]
    public async Task Signing_in_again_brings_the_member_back()
    {
        var member = IdentityTestData.LimitedAccessUser();
        member.ScheduleDeletion(IdentityTestData.Now, TimeSpan.FromDays(30));
        member.CancelDeletion();

        var users = Substitute.For<IUserRepository>();
        users.GetByIdsAsync(default!, default).ReturnsForAnyArgs(new List<User> { member });

        (await new MemberProfileService(users).ResolveAsync([member.Id])).Should().ContainKey(member.Id.Value);
    }
}
