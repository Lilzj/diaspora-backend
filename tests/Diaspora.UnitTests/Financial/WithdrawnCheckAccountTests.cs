using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Consumers.Trust;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Platform.Services.Abstractions;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>When a withdrawn check reaches the member's own money.</summary>
public sealed class WithdrawnCheckAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public async Task A_withdrawal_that_leaves_the_member_verified_leaves_their_money_alone()
    {
        var account = await WithdrawAsync(ended: false);

        account.CanDebit.Should().BeTrue();
        account.RestrictionReason.Should().BeNull();
    }

    /// <summary>Null is a message written before Trust said which. With money, that keeps the stricter reading.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task A_withdrawal_that_may_have_ended_it_restricts_the_account(bool? ended)
    {
        var account = await WithdrawAsync(ended);

        account.CanDebit.Should().BeFalse();
        account.RestrictionReason.Should().Be("The passport was altered.");
    }

    /// <summary>
    /// What stands now decides, because another check can be approved before this is heard (2 Jan 2027). Null keeps the
    /// stricter reading here too.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(null, false)]
    public async Task A_check_that_stands_by_now_keeps_the_account_open(bool? ended, bool open)
    {
        var account = await WithdrawAsync(ended, standsNow: true);

        account.CanDebit.Should().Be(open);
    }

    /// <summary>It belonged to somebody who has gone.</summary>
    [Fact]
    public async Task A_closed_account_stays_closed()
    {
        var account = await WithdrawAsync(ended: true, closed: true);

        account.Status.Should().Be(FinancialAccountStatus.Closed);
        account.RestrictionReason.Should().BeNull();
    }

    private static async Task<FinancialAccount> WithdrawAsync(
        bool? ended, bool standsNow = false, bool closed = false)
    {
        var account = FinancialAccount.Open(
            FinancialAccountId.New(), Owner, FinancialAccountType.Personal, "GBP", "A member", Now);
        account.Activate(Now);

        if (closed)
        {
            account.Close(Now);
        }

        var checks = Substitute.For<IMemberVerificationReader>();
        checks.IsVerifiedAsync(Owner, Arg.Any<CancellationToken>()).Returns(standsNow);

        var accounts = Substitute.For<IFinancialAccountRepository>();
        accounts.FindByOwnerAsync(Owner, FinancialAccountType.Personal, Arg.Any<CancellationToken>())
            .Returns(account);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        await new VerificationRevokedConsumer(accounts, checks, Substitute.For<IUnitOfWork>(), clock).Handle(
            new IntegrationEventNotification<VerificationRevokedIntegrationEvent>(
                new VerificationRevokedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Owner,
                    VerificationType = "Identity",
                    Reason = "The passport was altered.",
                    RevokedAt = Now,
                    EndedMemberVerification = ended
                }),
            CancellationToken.None);

        return account;
    }
}
