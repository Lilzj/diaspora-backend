using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.Providers.Application.Privacy;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Providers;

/// <summary>
/// The businesses a member must hand over before their account can be deleted — 22 Dec 2026, PR 4b. The
/// domain keeps a provider's last owner on it, and closing it would shut a business other people work in.
/// </summary>
public sealed class ProviderOwnershipBlockersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Who <see cref="ProviderOwnershipTests.Register"/> registers the business for.</summary>
    private static readonly UserId Member = UserId.From(Guid.Parse("00000000-0000-0000-0000-0000000000a1"));

    private readonly Provider _provider = ProviderOwnershipTests.Register();

    [Fact]
    public async Task The_only_owner_of_a_business_with_a_team_is_told_what_to_do_about_it()
    {
        Join(ProviderRole.Manager);

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("Providers");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.OwnsProviderWithMembers);
        ((int)blocker.Kind).Should().Be(9, "a kind is appended, never renumbered");
        blocker.SubjectId.Should().Be(_provider.Id.Value);
        blocker.SubjectName.Should().Be(_provider.Name.Value);
        blocker.Description.Should().Be(
            $"You are the only owner of {_provider.Name.Value}, and other people help run it. "
            + "Make one of them an owner, or close it, first.");
    }

    [Fact]
    public async Task It_clears_once_another_owner_exists()
    {
        var other = Join(ProviderRole.Manager);

        _provider.ChangeMemberRole(other, ProviderRole.Owner, Member).IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task It_clears_once_the_business_is_closed()
    {
        Join(ProviderRole.Editor);
        _provider.Close(Now, "Retiring.", Member).IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task An_archived_business_refuses_nothing()
    {
        Join(ProviderRole.Editor);
        _provider.Archive(Now, changedBy: Member).IsSuccess.Should().BeTrue();

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_deleted_business_refuses_nothing()
    {
        Join(ProviderRole.Editor);
        _provider.MarkDeleted(Now, userId: null);

        (await FindAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_business_with_nobody_else_on_its_team_refuses_nothing()
    {
        (await FindAsync()).Should().BeEmpty("the erasure closes it");
    }

    [Fact]
    public async Task Somebody_who_only_helps_run_a_business_is_refused_nothing()
    {
        var manager = Join(ProviderRole.Manager);

        (await FindAsync(manager)).Should().BeEmpty();
    }

    private UserId Join(ProviderRole role)
    {
        var userId = UserId.New();
        _provider.AddMember(ProviderMembershipId.New(), userId, role, Now, Member).IsSuccess.Should().BeTrue();

        return userId;
    }

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(UserId? member = null)
    {
        var providers = Substitute.For<IProviderMembership>();
        providers.ListWithTeamsAsync(member ?? Member, Arg.Any<CancellationToken>()).Returns([_provider]);

        return new ProviderOwnershipBlockers(providers).FindAsync((member ?? Member).Value);
    }
}
