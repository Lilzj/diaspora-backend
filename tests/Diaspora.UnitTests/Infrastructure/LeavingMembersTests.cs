using Diaspora.Domain.Identity.Repositories;
using Diaspora.Infrastructure.Services;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Infrastructure;

/// <summary>
/// Who is waiting for their account to be deleted, as everything asks that decides what the public may see
/// (23 Dec 2026).
/// </summary>
public sealed class LeavingMembersTests
{
    [Fact]
    public async Task It_knows_who_is_leaving_and_who_is_not()
    {
        var leaving = UserId.New();
        var members = new LeavingMembers(Accounts(leaving));

        (await members.ListAsync()).Should().Equal(leaving);
        (await members.IncludesAsync(leaving)).Should().BeTrue();
        (await members.IncludesAsync(UserId.New())).Should().BeFalse();
    }

    /// <summary>A list, its total and every module behind one page have to agree, and it is one small read.</summary>
    [Fact]
    public async Task It_is_read_once_for_a_request_also_when_nobody_is_leaving()
    {
        foreach (var accounts in (ILeavingAccounts[])[Accounts(), Accounts(UserId.New())])
        {
            var members = new LeavingMembers(accounts);

            for (var asked = 0; asked < 3; asked++)
            {
                await members.ListAsync();
                await members.IncludesAsync(UserId.New());
            }

            await accounts.Received(1).ListLeavingAsync(Arg.Any<CancellationToken>());
        }
    }

    /// <summary>Whoever signs in is a member again on the very next request, on every machine.</summary>
    [Fact]
    public async Task The_next_request_asks_again()
    {
        var member = UserId.New();
        var accounts = Accounts(member);

        (await new LeavingMembers(accounts).IncludesAsync(member)).Should().BeTrue();

        accounts.ListLeavingAsync(Arg.Any<CancellationToken>()).Returns([]);

        (await new LeavingMembers(accounts).IncludesAsync(member)).Should().BeFalse("they signed in");
    }

    private static ILeavingAccounts Accounts(params UserId[] leaving)
    {
        var accounts = Substitute.For<ILeavingAccounts>();
        accounts.ListLeavingAsync(Arg.Any<CancellationToken>()).Returns(leaving);

        return accounts;
    }
}
