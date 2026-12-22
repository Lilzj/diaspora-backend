using Diaspora.Modules.Creator.Application.Privacy;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Enums;
using Diaspora.Modules.Creator.Domain.Identifiers;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Creator.Options;
using Diaspora.Platform.Operations.Privacy;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Creator;

/// <summary>
/// Money a creator has earned and not received refuses the deletion of their account — 22 Dec 2026, PR 5a. It
/// takes as long to clear as an erasure takes to come due, so one earned during the wait would be lost.
/// </summary>
public sealed class CreatorEarningBlockersTests
{
    private static readonly Guid Member = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static readonly DateTimeOffset Earned = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

    private readonly ICreatorEarningRepository _earnings = Substitute.For<ICreatorEarningRepository>();

    [Fact]
    public async Task What_has_not_cleared_is_added_up_and_dated_by_the_last_of_it()
    {
        Pending(Earning(1_000, "GBP", 2, Earned.AddDays(-10)), Earning(250, "GBP", 2, Earned));

        var blocker = (await FindAsync()).Should().ContainSingle().Subject;

        blocker.Module.Should().Be("Creator");
        blocker.Kind.Should().Be(AccountDeletionBlockerKind.PendingEarnings);
        ((int)blocker.Kind).Should().Be(10, "a kind is appended, never renumbered");
        blocker.Amount.Should().Be(12.50m);
        blocker.Currency.Should().Be("GBP");
        blocker.Description.Should().Be(
            "You have 12.50 GBP of creator earnings that have not reached your wallet yet. "
            + "They will by 14 Jan 2027. Withdraw them first.");
    }

    [Fact]
    public async Task Each_currency_is_its_own_and_one_without_cents_has_none()
    {
        Pending(Earning(1_000, "GBP", 2, Earned), Earning(5_000, "XAF", 0, Earned));

        (await FindAsync()).Select(blocker => (blocker.Currency, blocker.Amount))
            .Should().Equal(("GBP", 10.00m), ("XAF", 5_000m));
    }

    [Fact]
    public async Task Nothing_pending_refuses_nothing()
    {
        Pending();

        (await FindAsync()).Should().BeEmpty();
    }

    private void Pending(params CreatorEarning[] earnings) =>
        _earnings.ListPendingForUserAsync(Member, Arg.Any<CancellationToken>()).Returns(earnings);

    private Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync() =>
        new CreatorEarningBlockers(
            _earnings, Microsoft.Extensions.Options.Options.Create(new CreatorRevenueShareOptions { ClearingDays = 30 }))
            .FindAsync(Member);

    private static CreatorEarning Earning(long share, string currency, int exponent, DateTimeOffset at) =>
        CreatorEarning.Record(
            CreatorId.New(), Member, CreatorEarningSource.Donation, share, share, currency, exponent,
            $"donation.completed:{Guid.NewGuid():N}", "campaign", Guid.NewGuid(), Guid.NewGuid(), at).Value;
}
