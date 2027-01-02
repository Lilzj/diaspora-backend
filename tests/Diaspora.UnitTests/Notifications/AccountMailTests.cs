using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Domain.Catalog;
using Diaspora.Modules.Notifications.Domain.Enums;
using Diaspora.Modules.Notifications.Domain.Identifiers;
using Diaspora.Modules.Notifications.Domain.Preferences;
using Diaspora.Modules.Notifications.Domain.ValueObjects;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Throttling;
using Diaspora.Modules.Notifications.Infrastructure.Channels;
using Diaspora.Modules.Notifications.Options;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// Verification results reach the mailbox even though email starts switched off.
/// <para>
/// Decided 7 Oct 2026. Before it, an approval's email was suppressed as <c>ChannelDisabled</c> for
/// every member who had never opened their notification settings — which is every new member,
/// because email defaults to off — so the only copy went to the inbox of an app the member was
/// locked out of.
/// </para>
/// </summary>
public sealed class AccountMailTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly UserId Member = UserId.From(Guid.NewGuid());

    [Theory]
    [InlineData("platform.welcome")]
    [InlineData("trust.verification.approved")]
    [InlineData("trust.verification.member-verified")]
    [InlineData("trust.verification.approved-in-part")]
    [InlineData("trust.verification.rejected")]
    [InlineData("trust.verification.expired")]
    [InlineData("moderation.case.restored")]
    [InlineData("trust.verification.more-information")]
    [InlineData("organizations.ownership.offered")]
    [InlineData("communities.ownership.offered")]
    [InlineData("billing.organization-wallet.asked-back")]
    [InlineData("billing.organization-wallet.taken-back")]
    [InlineData("billing.organization-wallet.status")]
    public async Task What_a_member_has_to_answer_or_was_waiting_for_is_emailed_with_email_switched_off(string ruleKey)
    {
        var email = await EmailPlanAsync(ruleKey, NewMember());

        email.Outcome.Should().NotBe(DeliveryStatus.Suppressed, email.ReasonCode);
    }

    [Fact]
    public async Task Any_other_message_still_respects_the_switch()
    {
        // The exception is a list of rules, not "everything High".
        var email = await EmailPlanAsync("financial.wallet.status-changed", NewMember());

        email.Outcome.Should().Be(DeliveryStatus.Suppressed);
        email.ReasonCode.Should().Be(SuppressionReasons.ChannelDisabled);
    }

    /// <summary>Nothing has to be said about the kind of message as well (24 Dec 2026).</summary>
    [Fact]
    public async Task Any_other_message_is_emailed_once_the_switch_is_on()
    {
        var email = await EmailPlanAsync("financial.wallet.status-changed", WithEmailOn());

        email.Outcome.Should().NotBe(DeliveryStatus.Suppressed, email.ReasonCode);
    }

    [Fact]
    public async Task Do_not_disturb_still_holds_it()
    {
        // A specific, deliberate choice by the member. Only the default-off switch is passed.
        var preference = NewMember();
        preference.SetDoNotDisturb(true);

        var email = await EmailPlanAsync("trust.verification.approved", preference);

        email.Outcome.Should().Be(DeliveryStatus.Suppressed);
        email.ReasonCode.Should().Be(SuppressionReasons.DoNotDisturb);
    }

    [Fact]
    public async Task A_muted_verification_category_still_holds_it()
    {
        var preference = NewMember();
        preference.SetCategory(CategoryPreference.Create("trust", isMuted: true));

        var email = await EmailPlanAsync("trust.verification.approved", preference);

        email.Outcome.Should().Be(DeliveryStatus.Suppressed);
        email.ReasonCode.Should().Be(SuppressionReasons.CategoryMuted);
    }

    /// <summary>
    /// Each of these emails carries the link, so what somebody answers with it holds for each of them (owner,
    /// 23 Dec 2026). Until then the link switched off a switch that the first two never asked about.
    /// </summary>
    [Theory]
    [InlineData("trust.verification.approved", NotificationPriority.High)]
    [InlineData("trust.verification.revoked", NotificationPriority.Critical)]
    [InlineData("financial.wallet.status-changed", NotificationPriority.High)]
    public async Task An_unsubscribe_holds_every_email_of_that_kind(string ruleKey, NotificationPriority priority)
    {
        var preference = WithEmailOn();

        (await EmailPlanAsync(ruleKey, preference, priority)).Outcome.Should().NotBe(DeliveryStatus.Suppressed);

        Unsubscribe(preference);

        var email = await EmailPlanAsync(ruleKey, preference, priority);

        email.Outcome.Should().Be(DeliveryStatus.Suppressed);
        email.ReasonCode.Should().Be(SuppressionReasons.Unsubscribed);
    }

    /// <summary>Its emails carry no link. This is a member who had used one before it became such a category.</summary>
    [Fact]
    public async Task A_category_nobody_may_switch_off_is_emailed_all_the_same()
    {
        var preference = WithEmailOn();
        Unsubscribe(preference);

        var category = NotificationCategory.Create(
            NotificationCategoryId.New(), "trust", "Verification", "Trust", NotificationPriority.High, Now,
            isMandatory: true).Value;

        var email = await EmailPlanAsync(
            "trust.verification.revoked", preference, NotificationPriority.Critical, category);

        email.Outcome.Should().NotBe(DeliveryStatus.Suppressed, email.ReasonCode);
    }

    private static NotificationPreference WithEmailOn()
    {
        var preference = NewMember();
        preference.SetChannel(NotificationChannelKind.Email, true);

        return preference;
    }

    private static void Unsubscribe(NotificationPreference preference) =>
        preference.Unsubscribe("trust", CategoryPreference.Sources.EmailLink, Now, isMandatory: false)
            .IsSuccess.Should().BeTrue();

    private static NotificationPreference NewMember() =>
        NotificationPreference.CreateDefault(NotificationPreferenceId.New(), Member, Now);

    private static async Task<ChannelPlan> EmailPlanAsync(
        string ruleKey,
        NotificationPreference preference,
        NotificationPriority priority = NotificationPriority.High,
        NotificationCategory? category = null)
    {
        var channel = Substitute.For<INotificationChannel>();
        channel.Kind.Returns(NotificationChannelKind.Email);
        channel.IsAvailable.Returns(true);

        var throttle = new OpenThrottle();

        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(Now);

        var rule = NotificationRule.Create(
            NotificationRuleId.New(),
            ruleKey,
            "SomeIntegrationEvent",
            "member",
            "some.template",
            "trust",
            priority,
            DeliveryPolicy.Immediate,
            [NotificationChannelKind.InApp, NotificationChannelKind.Email],
            "Notifications",
            Now).Value;

        var resolver = new DeliveryPolicyResolver(new NotificationChannelRegistry([channel]), throttle, clock);

        var plans = await resolver.ResolveAsync(
            NotificationRecipientContext.For(Member, preference, Options.Create(new NotificationOptions())),
            rule,
            category,
            priority,
            scheduledFor: null);

        return plans.Single(plan => plan.Channel == NotificationChannelKind.Email);
    }
}

/// <summary>Never throttles. The resolver's throttle step is not what these tests are about.</summary>
file sealed class OpenThrottle : INotificationThrottle
{
    public ValueTask<bool> TryAcquireAsync(
        UserId userId,
        NotificationChannelKind channel,
        NotificationPriority priority,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(true);

    public ValueTask<bool> TryAcquireStreamAsync(
        UserId userId,
        NotificationChannelKind channel,
        string streamKey,
        CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
}
