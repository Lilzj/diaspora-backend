using System.ComponentModel.DataAnnotations;
using Diaspora.Infrastructure.Identity.Options;
using Diaspora.Infrastructure.Identity.Policies;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Identity;

/// <summary>
/// The deletion settings — 21 Dec 2026. Thirty days is the owner's decision and the default; a
/// deployment may set another wait, and a value outside the bounds stops the host rather than
/// erasing accounts on the day they ask.
/// </summary>
public sealed class AccountDeletionSettingsTests
{
    [Fact]
    public void The_defaults_are_the_owners_decision()
    {
        var options = new IdentityModuleOptions();

        options.AccountDeletionWaitDays.Should().Be(30);
        options.AccountDeletionPostponeDays.Should().Be(7);
        options.EnableAccountErasureSweep.Should().BeTrue();
        options.AccountErasureSweepMinutes.Should().Be(60);
    }

    [Fact]
    public void The_wait_a_deployment_sets_is_the_wait_a_request_is_given()
    {
        // The integration suite cannot tell this apart from the default: both are thirty days.
        var policies = new IdentityPolicyProvider(
            new StaticOptionsMonitor<OtpOptions>(new OtpOptions()),
            new StaticOptionsMonitor<LockoutOptions>(new LockoutOptions()),
            new StaticOptionsMonitor<PasswordPolicyOptions>(new PasswordPolicyOptions()),
            new StaticOptionsMonitor<RefreshTokenOptions>(new RefreshTokenOptions()),
            new StaticOptionsMonitor<JwtOptions>(new JwtOptions()),
            new StaticOptionsMonitor<IdentityModuleOptions>(new IdentityModuleOptions { AccountDeletionWaitDays = 14 }));

        policies.Current.AccountDeletionWait.Should().Be(TimeSpan.FromDays(14));
    }

    [Theory]
    [InlineData(nameof(IdentityModuleOptions.AccountDeletionWaitDays), 0)]
    [InlineData(nameof(IdentityModuleOptions.AccountDeletionWaitDays), 366)]
    [InlineData(nameof(IdentityModuleOptions.AccountDeletionPostponeDays), 0)]
    [InlineData(nameof(IdentityModuleOptions.AccountDeletionPostponeDays), 91)]
    [InlineData(nameof(IdentityModuleOptions.AccountErasureSweepMinutes), 4)]
    [InlineData(nameof(IdentityModuleOptions.AccountErasureSweepMinutes), 1441)]
    public void A_value_out_of_bounds_is_refused_at_start(string setting, int value)
    {
        var options = new IdentityModuleOptions();
        typeof(IdentityModuleOptions).GetProperty(setting)!.SetValue(options, value);

        var valid = Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true);

        valid.Should().BeFalse();
    }
}
