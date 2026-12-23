using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Providers;

/// <summary>What Media is told when somebody arranges a business's photographs (23 Dec 2026).</summary>
public sealed class ProviderMediaPolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Whoever_may_edit_a_business_changes_it()
    {
        var provider = ProviderOwnershipTests.Register();
        var owner = provider.Members.Single().UserId;

        (await ChangesAsync(owner)).Should().BeTrue();
        (await ChangesAsync(Join(ProviderRole.Manager))).Should().BeTrue();
        (await ChangesAsync(Join(ProviderRole.Editor))).Should().BeTrue();
        (await ChangesAsync(Join(ProviderRole.Contributor))).Should().BeFalse("they are named on it and change nothing");
        (await ChangesAsync(UserId.New())).Should().BeFalse();
        (await ChangesAsync(UserId.New(), "Admin")).Should().BeFalse("staff act on one through its moderation case");
        (await ChangesAsync(caller: null)).Should().BeFalse();

        UserId Join(ProviderRole role)
        {
            var person = UserId.New();
            provider.AddMember(ProviderMembershipId.New(), person, role, Now, owner).IsSuccess.Should().BeTrue();

            return person;
        }

        async Task<bool> ChangesAsync(UserId? caller, string? role = null)
        {
            var providers = Substitute.For<IProviderRepository>();
            providers.GetForReadAsync(provider.Id, Arg.Any<CancellationToken>()).Returns(provider);

            var currentUser = Substitute.For<ICurrentUser>();
            currentUser.UserId.Returns(caller);
            currentUser.Role.Returns(role);

            var authorization = new ProviderAuthorizationService(currentUser, Substitute.For<IProviderMembership>());

            return await new ProviderMediaPolicy(providers, authorization).CanManageOwnerAsync(provider.Id.Value);
        }
    }
}
