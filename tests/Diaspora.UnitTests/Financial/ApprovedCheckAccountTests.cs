using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Contracts.Trust.V1.Verification;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Consumers.Trust;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Modules.Financial.Domain.Wallets;
using Diaspora.Modules.Financial.Extensibility.Provisioning;
using Diaspora.Modules.Financial.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Financial;

/// <summary>When an approved check reaches the member's own money.</summary>
public sealed class ApprovedCheckAccountTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static readonly Guid Owner = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>Null is a message written before Trust said which. With money, that keeps the stricter reading.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(null, false)]
    public async Task Only_an_approval_that_verifies_the_member_lifts_a_restriction(bool? verifies, bool lifted)
    {
        var account = Opened();
        account.Restrict("The passport was altered.", Now);

        await ApproveAsync(account, verifies);

        account.CanDebit.Should().Be(lifted);
        account.RestrictionReason.Should().Be(lifted ? null : "The passport was altered.");
    }

    /// <summary>It can be heard after the last check has gone (2 Jan 2027).</summary>
    [Fact]
    public async Task An_approval_lifts_nothing_once_no_check_stands()
    {
        var account = Opened();
        account.Restrict("The passport was altered.", Now);

        await ApproveAsync(account, verifies: true, standsNow: false);

        account.CanDebit.Should().BeFalse();
        account.RestrictionReason.Should().Be("The passport was altered.");
    }

    /// <summary>A confirmed phone number opens most of them, and it verifies nobody.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task Any_whole_approval_opens_an_account_that_was_never_restricted(bool? verifies)
    {
        var account = Opened();

        await ApproveAsync(account, verifies, standsNow: false);

        account.CanDebit.Should().BeTrue();
    }

    private static FinancialAccount Opened() =>
        FinancialAccount.Open(
            FinancialAccountId.New(), Owner, FinancialAccountType.Personal, "GBP", "A member", Now);

    private static async Task ApproveAsync(FinancialAccount account, bool? verifies, bool standsNow = true)
    {
        var accounts = Substitute.For<IFinancialAccountRepository>();
        accounts.FindByOwnerAsync(Owner, FinancialAccountType.Personal, Arg.Any<CancellationToken>())
            .Returns(account);

        var wallets = Substitute.For<IWalletRepository>();
        wallets.ListByAccountAsync(account.Id, Arg.Any<CancellationToken>()).Returns([]);

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var identities = new FinancialIdentityService(
            accounts,
            wallets,
            Substitute.For<IWalletProvisioningPolicy>(),
            new FakeErasedMembers(),
            Substitute.For<IGuidGenerator>(),
            clock,
            Microsoft.Extensions.Options.Options.Create(new FinancialOptions()));

        var checks = Substitute.For<IMemberVerificationReader>();
        checks.IsVerifiedAsync(Owner, Arg.Any<CancellationToken>()).Returns(standsNow);

        await new VerificationApprovedConsumer(accounts, identities, checks, Substitute.For<IUnitOfWork>()).Handle(
            new IntegrationEventNotification<VerificationApprovedIntegrationEvent>(
                new VerificationApprovedIntegrationEvent
                {
                    VerificationId = Guid.NewGuid(),
                    UserId = Owner,
                    VerificationType = "Identity",
                    Partial = false,
                    ApprovedAt = Now,
                    VerifiesMember = verifies
                }),
            CancellationToken.None);
    }
}
