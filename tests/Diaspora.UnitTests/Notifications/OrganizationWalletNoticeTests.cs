using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers.Financial;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Routing;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What the people who run an organization read about its money (1 Jan 2027), each through the consumer, the rule and the
/// template the platform ships with.
/// </summary>
public sealed class OrganizationWalletNoticeTests
{
    private const string Name = "Lagos Supper Club";
    private const string Entry = "Entry to Supper in March";

    private static readonly DateTimeOffset Now = new(2027, 1, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Organization = Guid.NewGuid();
    private static readonly Guid Recipient = Guid.NewGuid();
    private static readonly Guid Payment = Guid.NewGuid();

    public static TheoryData<string> AboutPayments =>
    [
        OrganizationWalletNoticeKinds.Received,
        OrganizationWalletNoticeKinds.AskedBack,
        OrganizationWalletNoticeKinds.Kept,
        OrganizationWalletNoticeKinds.GivenBack,
        OrganizationWalletNoticeKinds.TakenBack
    ];

    public static TheoryData<string> Everything =>
    [
        OrganizationWalletNoticeKinds.Received,
        OrganizationWalletNoticeKinds.AskedBack,
        OrganizationWalletNoticeKinds.Kept,
        OrganizationWalletNoticeKinds.GivenBack,
        OrganizationWalletNoticeKinds.TakenBack,
        OrganizationWalletNoticeKinds.TakenOut,
        OrganizationWalletNoticeKinds.WalletFrozen,
        OrganizationWalletNoticeKinds.WalletClosed,
        OrganizationWalletNoticeKinds.WalletOpen
    ];

    [Theory]
    [MemberData(nameof(AboutPayments))]
    public void A_notice_about_a_payment_says_for_what_and_how_much_and_opens_it(string kind)
    {
        var (_, title, body, _, route) = Read(kind);

        title.Should().Contain("25.00 GBP");
        body.Should().StartWith($"{Entry}: ").And.Contain("25.00 GBP").And.Contain(Name);
        route.Should().Be($"/wallet/payments/{Payment}");
    }

    [Fact]
    public void Money_taken_out_opens_the_wallet_that_says_who_it_was()
    {
        var (_, title, body, _, route) = Read(OrganizationWalletNoticeKinds.TakenOut);

        title.Should().Be("25.00 GBP was taken out of an organisation’s wallet");
        body.Should().Be(
            "An owner moved 25.00 GBP from the wallet of Lagos Supper Club into their own. The wallet shows who it was, and when.");
        route.Should().Be($"/community-life/org/wallet/{Organization}");
    }

    [Theory]
    [InlineData(OrganizationWalletNoticeKinds.WalletFrozen, "frozen", true)]
    [InlineData(OrganizationWalletNoticeKinds.WalletClosed, "closed", false)]
    [InlineData(OrganizationWalletNoticeKinds.WalletOpen, "open again", false)]
    public void What_staff_did_to_the_wallet_is_said_with_the_reason_and_an_appeal_where_there_is_one(
        string kind, string now, bool canAppeal)
    {
        var (_, title, body, _, route) = Read(kind, "Two payments were reported.");

        title.Should().Be($"An organisation’s GBP wallet is {now}");
        body.Should().StartWith("This is the wallet of Lagos Supper Club. Reason: Two payments were reported. ");
        body.Contains("Profile, Appeals", StringComparison.Ordinal).Should().Be(canAppeal);
        route.Should().Be($"/community-life/org/wallet/{Organization}");
    }

    /// <summary>That somebody belongs to a mosque, a union or a support group is for them to say.</summary>
    [Theory]
    [MemberData(nameof(Everything))]
    public void A_locked_phone_names_neither_the_organisation_nor_what_was_paid_for(string kind)
    {
        var (_, title, _, phone, _) = Read(kind);

        phone.Should().NotBeNullOrEmpty("without one the phone shows the whole body");
        $"{title} {phone}".Should().NotContain(Name).And.NotContain(Entry).And.Contain("organisation");
    }

    /// <summary>An event for a hundred people is a hundred payments, and each goes to everybody who runs it.</summary>
    [Theory]
    [InlineData(OrganizationWalletNoticeKinds.Received, 1)]
    [InlineData(OrganizationWalletNoticeKinds.GivenBack, 1)]
    [InlineData(OrganizationWalletNoticeKinds.Kept, 2)]
    [InlineData(OrganizationWalletNoticeKinds.AskedBack, 3)]
    [InlineData(OrganizationWalletNoticeKinds.TakenBack, 3)]
    [InlineData(OrganizationWalletNoticeKinds.TakenOut, 3)]
    [InlineData(OrganizationWalletNoticeKinds.WalletFrozen, 3)]
    public void What_has_to_be_answered_or_stopped_rings_the_phone_and_what_came_in_does_not(string kind, int channels)
    {
        NotificationChannelKind[] every =
            [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email];

        Read(kind).Rule.Channels.Should().Equal(every.Take(channels));
    }

    [Fact]
    public void Only_what_can_happen_again_to_the_same_thing_sets_a_window() =>
        new OrganizationWalletNotificationRuleContributor().GetRules()
            .Where(rule => rule.DeduplicationWindow is not null)
            .ToDictionary(rule => rule.Key, rule => rule.DeduplicationWindow!.Value)
            .Should().BeEquivalentTo(new Dictionary<string, TimeSpan>
            {
                ["billing.organization-wallet.kept"] = TimeSpan.FromMinutes(1),
                ["billing.organization-wallet.status"] = TimeSpan.Zero
            });

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    private sealed record Message(NotificationRuleSeed Rule, string Title, string Body, string? Phone, string? Route);

    private static Message Read(string kind, string? reason = null)
    {
        var isWallet = kind.StartsWith("Wallet", StringComparison.Ordinal);
        var dispatcher = new RecordingDispatcher();

        new OrganizationWalletNoticeConsumer(dispatcher)
            .Handle(
                new IntegrationEventNotification<OrganizationWalletNoticeIntegrationEvent>(
                    new OrganizationWalletNoticeIntegrationEvent
                    {
                        OrganizationId = Organization,
                        OrganizationName = Name,
                        RecipientUserId = Recipient,
                        Kind = kind,
                        SubjectId = Guid.NewGuid(),
                        PaymentIntentId = isWallet || kind == OrganizationWalletNoticeKinds.TakenOut ? null : Payment,
                        AmountMinorUnits = isWallet ? null : 2_500,
                        Currency = "GBP",
                        Exponent = 2,
                        Text = isWallet ? reason : kind == OrganizationWalletNoticeKinds.TakenOut ? null : Entry,
                        HappenedAt = Now
                    }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        var trigger = dispatcher.Triggers.Should().ContainSingle().Subject;
        trigger.RecipientUserId.Value.Should().Be(Recipient);

        var rule = new OrganizationWalletNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule => rule.EventName == trigger.EventName && rule.Audience == trigger.Audience).Subject;

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(
                        new OrganizationWalletNotificationTemplateContributor().GetTemplates()
                            .Single(template => template.Key == rule.TemplateKey),
                        new FakeGuidGenerator(),
                        Now)!,
                Language = "en",
                Values = trigger.Values,
                Count = trigger.Count
            });

        rendered.IsSuccess.Should().BeTrue();

        return new Message(
            rule, rendered.Value.Title, rendered.Value.Body, rendered.Value.ShortBody, rendered.Value.Route);
    }

    private sealed class RecordingDispatcher : INotificationDispatcher
    {
        private readonly List<NotificationTrigger> _triggers = [];

        public IReadOnlyList<NotificationTrigger> Triggers => _triggers;

        public Task<Result<NotificationDispatchResult>> DispatchAsync(
            NotificationTrigger trigger, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(trigger);

            _triggers.Add(trigger);

            return Task.FromResult(
                Result.Success(NotificationDispatchResult.Nothing(trigger.RecipientUserId)));
        }

        public Task CallOffAsync(
            UserId recipientUserId,
            string sourceModule,
            string subjectType,
            string subjectId,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
