using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Financial.V1.Events;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Modules.Notifications.Application.Consumers;
using Diaspora.Modules.Notifications.Application.Consumers.Financial;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;
using FluentAssertions;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// PSR-1.1's Communication ↔ Financial integration.
/// <para>
/// <b>B13 seeded a <c>billing</c> category — "Payments and receipts" — and for two phases nothing
/// routed to it.</b> B15 shipped seventeen published contracts, stated that it "creates no
/// notification, ever", and named the six a communication platform would most obviously act on. Both
/// halves were right and the join between them was never made. These tests pin the join.
/// </para>
/// <para>
/// <b>Every consumer here is built with a dispatcher that does nothing</b>, exactly as B13.1's
/// recipient tests are. If a financial consumer needed anything but the payload to decide who to
/// address, it could not be constructed this way — and the two that legitimately cannot decide from
/// an older payload say so by producing nothing.
/// </para>
/// </summary>
public sealed class FinancialNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 8, 5, 9, 0, 0, TimeSpan.Zero);

    private static readonly Guid Member = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Subject = Guid.Parse("22222222-2222-2222-2222-222222222222");

    // ── Anonymity ────────────────────────────────────────────────────────

    /// <summary>
    /// <b>An anonymous donation produces no receipt, and B15 says why: the contract "carries no
    /// identifier to send it to".</b> Honoured here even when a donor identifier is present, because
    /// anonymity is a promise about the donation and not merely an absence of data.
    /// </summary>
    [Fact]
    public void An_anonymous_donation_receipts_nobody()
    {
        var triggers = Translate(
            dispatcher => new DonationCompletedConsumer(dispatcher),
            Donation(donorUserId: Member, isAnonymous: true));

        triggers.Should().BeEmpty();
    }

    /// <summary>A donation with no donor on it cannot be receipted, flag or no flag.</summary>
    [Fact]
    public void A_donation_with_no_donor_receipts_nobody()
    {
        var triggers = Translate(
            dispatcher => new DonationCompletedConsumer(dispatcher),
            Donation(donorUserId: null, isAnonymous: false));

        triggers.Should().BeEmpty();
    }

    /// <summary>A named donor gets a receipt addressed to them, carrying the reference.</summary>
    [Fact]
    public void A_named_donor_gets_a_receipt()
    {
        var triggers = Translate(
            dispatcher => new DonationCompletedConsumer(dispatcher),
            Donation(donorUserId: Member, isAnonymous: false));

        triggers.Should().ContainSingle();
        triggers[0].RecipientUserId.Value.Should().Be(Member);
        triggers[0].Audience.Should().Be("donor");
        triggers[0].Values["receiptReference"].Should().Be("DN-2026-000481");
    }

    /// <summary>Anonymity works identically for a community contribution.</summary>
    [Fact]
    public void An_anonymous_contribution_receipts_nobody()
    {
        var triggers = Translate(
            dispatcher => new CommunityContributionCompletedConsumer(dispatcher),
            Contribution(contributorUserId: Member, isAnonymous: true));

        triggers.Should().BeEmpty();
    }

    // ── The non-monetary receipt ─────────────────────────────────────────

    /// <summary>
    /// <b>Three of B15's five contribution kinds are not money</b>, so this is the one receipt on the
    /// platform whose amount may be a duration. A currency format would have to invent a currency for
    /// the pledges that have none.
    /// </summary>
    [Fact]
    public void A_pledged_contribution_is_receipted_in_the_unit_it_was_pledged_in()
    {
        var triggers = Translate(
            dispatcher => new CommunityContributionCompletedConsumer(dispatcher),
            Contribution(contributorUserId: Member, pledgeQuantity: 12m, pledgeUnit: "hours"));

        triggers.Should().ContainSingle();
        triggers[0].Values["contribution"].Should().Be("12 hours");
    }

    /// <summary>A monetary contribution is receipted as money.</summary>
    [Fact]
    public void A_monetary_contribution_is_receipted_as_money()
    {
        var triggers = Translate(
            dispatcher => new CommunityContributionCompletedConsumer(dispatcher),
            Contribution(contributorUserId: Member, amountMinorUnits: 500_000, currency: "NGN"));

        triggers[0].Values["contribution"].Should().Be("5000.00 NGN");
    }

    /// <summary>
    /// A pledge of a skill has no quantity and no sum. Falling back to the kind is clumsy; a receipt
    /// with a blank where the contribution should be is worse.
    /// </summary>
    [Fact]
    public void A_contribution_with_neither_sum_nor_quantity_still_says_something()
    {
        var triggers = Translate(
            dispatcher => new CommunityContributionCompletedConsumer(dispatcher),
            Contribution(contributorUserId: Member, kind: "Skill"));

        triggers[0].Values["contribution"].Should().Be("Skill");
    }

    // ── The wallet owner type, and why the contract was enriched ─────────

    /// <summary>
    /// <b>The defect this integration surfaced.</b> A wallet is owned by a member, an organization, a
    /// provider, a business or the platform itself, and <c>WalletStatusChangedIntegrationEvent</c>
    /// carried an owner identifier with nothing saying which. A consumer addressing it directly would
    /// have posted "your wallet was frozen" to an organization id — resolving to nobody, silently.
    /// The platform's own revenue wallet would have been the loudest case: operations freeze and thaw
    /// it routinely.
    /// </summary>
    [Theory]
    [InlineData("Organization")]
    [InlineData("Provider")]
    [InlineData("Business")]
    [InlineData("Platform")]
    public void A_wallet_that_belongs_to_nobody_in_particular_tells_nobody(string ownerType)
    {
        var triggers = Translate(
            dispatcher => new WalletStatusChangedConsumer(dispatcher),
            Wallet(ownerType));

        triggers.Should().BeEmpty();
    }

    /// <summary>
    /// <b>An event published before the enrichment carries no owner type and produces nothing.</b>
    /// Every such event is in an outbox table and can be replayed. A receipt nobody receives is
    /// recoverable; a private financial fact delivered to the wrong account is not.
    /// </summary>
    [Fact]
    public void A_wallet_event_from_before_the_enrichment_tells_nobody()
    {
        var triggers = Translate(
            dispatcher => new WalletStatusChangedConsumer(dispatcher),
            Wallet(ownerType: null));

        triggers.Should().BeEmpty();
    }

    /// <summary>A member's own wallet is the one case that produces a message.</summary>
    [Fact]
    public void A_members_own_wallet_tells_the_member()
    {
        var triggers = Translate(
            dispatcher => new WalletStatusChangedConsumer(dispatcher),
            Wallet("Personal"));

        triggers.Should().ContainSingle();
        triggers[0].RecipientUserId.Value.Should().Be(Member);
        triggers[0].Values["status"].Should().Be("Frozen");
        triggers[0].GroupKey.Should().NotBeNull("the inbox groups one wallet's notices");
    }

    // ── Renewals ─────────────────────────────────────────────────────────

    /// <summary>
    /// <b>A renewal produces nothing.</b> B15 publishes one contract for the first activation and for
    /// every monthly renewal after it. Telling a member their plan is active on the same day every
    /// month for a year is how the billing category — the category that also carries their payment
    /// failures — gets muted.
    /// </summary>
    [Fact]
    public void A_renewal_is_not_an_announcement()
    {
        var triggers = Translate(
            dispatcher => new SubscriptionActivatedConsumer(dispatcher),
            Subscription(isRenewal: true));

        triggers.Should().BeEmpty();
    }

    /// <summary>A first activation is announced, and so is a trial's.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_first_activation_is_announced(bool isTrial)
    {
        var triggers = Translate(
            dispatcher => new SubscriptionActivatedConsumer(dispatcher),
            Subscription(isRenewal: false, isTrial: isTrial));

        triggers.Should().ContainSingle();
        triggers[0].Values["tier"].Should().Be("Premium");
    }

    // ── Payments ─────────────────────────────────────────────────────────

    /// <summary>
    /// A decline with neither a message nor a code still renders a sentence. A body reading
    /// "Reason: " with nothing after it looks like a broken platform rather than an unexplained
    /// decline.
    /// </summary>
    [Fact]
    public void A_decline_with_no_explanation_still_reads_as_a_sentence()
    {
        var triggers = Translate(
            dispatcher => new PaymentFailedConsumer(dispatcher),
            new PaymentFailedIntegrationEvent
            {
                PaymentIntentId = Subject,
                PayerUserId = Member,
                AmountMinorUnits = 120_000,
                Currency = "NGN",
                IsRetryable = true,
                FailedAt = Now
            });

        triggers[0].Values["reason"].Should().Be("the payment was declined");
        triggers[0].Values["amount"].Should().Be("1200.00 NGN");
    }

    /// <summary>The provider's own words are preferred over its code, and its code over nothing.</summary>
    [Fact]
    public void A_decline_prefers_the_providers_own_words()
    {
        var triggers = Translate(
            dispatcher => new PaymentFailedConsumer(dispatcher),
            new PaymentFailedIntegrationEvent
            {
                PaymentIntentId = Subject,
                PayerUserId = Member,
                AmountMinorUnits = 120_000,
                Currency = "NGN",
                FailureCode = "insufficient_funds",
                FailureMessage = "Insufficient funds",
                IsRetryable = true,
                FailedAt = Now
            });

        triggers[0].Values["reason"].Should().Be("Insufficient funds");
    }

    // ── Placements ───────────────────────────────────────────────────────

    /// <summary>
    /// The purchaser is told, not the subject's owner. B15 allows a placement to be bought over
    /// somebody else's listing and the person who paid is the one entitled to know it started.
    /// </summary>
    [Fact]
    public void A_placement_addresses_whoever_paid_for_it()
    {
        var triggers = Translate(
            dispatcher => new PlacementActivatedConsumer(dispatcher),
            new PlacementActivatedIntegrationEvent
            {
                PlacementId = Subject,
                SubjectType = "MarketplaceListing",
                SubjectId = Guid.NewGuid(),
                Kind = "Boost",
                PurchasedByUserId = Member,
                PriorityWeight = 0.9m,
                ProductCode = "boost-7d",
                StartsAt = Now,
                ActivatedAt = Now
            });

        triggers.Should().ContainSingle();
        triggers[0].RecipientUserId.Value.Should().Be(Member);
        triggers[0].Audience.Should().Be("purchaser");
    }

    /// <summary>
    /// <b>The priority weight is not in the message.</b> It is the number B14's ranking reads; a
    /// member told their boost is worth 0.9 would reasonably ask 0.9 of what, and there is no honest
    /// answer that does not describe the ranking engine.
    /// </summary>
    [Fact]
    public void A_placement_message_does_not_quote_the_ranking_weight()
    {
        var triggers = Translate(
            dispatcher => new PlacementActivatedConsumer(dispatcher),
            new PlacementActivatedIntegrationEvent
            {
                PlacementId = Subject,
                SubjectType = "MarketplaceListing",
                SubjectId = Guid.NewGuid(),
                Kind = "Boost",
                PurchasedByUserId = Member,
                PriorityWeight = 0.9m,
                ProductCode = "boost-7d",
                StartsAt = Now,
                ActivatedAt = Now
            });

        triggers[0].Values.Keys.Should().NotContain(
            key => key.Contains("weight", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>It was live before they bought more days, and it is live now.</summary>
    [Fact]
    public void More_days_for_a_placement_are_not_announced_as_a_start() =>
        Translate(
            dispatcher => new PlacementActivatedConsumer(dispatcher),
            new PlacementActivatedIntegrationEvent
            {
                PlacementId = Subject,
                SubjectType = "MarketplaceListing",
                SubjectId = Guid.NewGuid(),
                Kind = "Boost",
                PurchasedByUserId = Member,
                PriorityWeight = 0.9m,
                ProductCode = "boost-7d",
                StartsAt = Now,
                ActivatedAt = Now,
                IsRenewal = true
            }).Should().BeEmpty();

    /// <summary>Whoever paid hears it while there is still time to add days (1 Jan 2027).</summary>
    [Fact]
    public void Whoever_paid_hears_ahead_that_a_placement_ends()
    {
        var told = Translate(dispatcher => new PlacementExpiringConsumer(dispatcher), Ending())
            .Should().ContainSingle().Subject;

        told.RecipientUserId.Value.Should().Be(Member);
        new FinancialNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == typeof(PlacementExpiringIntegrationEvent).FullName && rule.Audience == told.Audience)
            .Which.TemplateKey.Should().Be(NotificationTemplateKeys.PlacementEnding);
    }

    /// <summary>One that ended before its first day was never live, so it has not finished either (24 Dec 2026).</summary>
    [Theory]
    [InlineData("Expired", null, NotificationTemplateKeys.PlacementEnded)]
    [InlineData("Cancelled", true, NotificationTemplateKeys.PlacementEnded)]
    [InlineData("Cancelled", false, NotificationTemplateKeys.PlacementNotStarted)]
    public void Whoever_paid_hears_that_a_placement_finished_or_that_it_will_not_start(
        string status, bool? hasRun, string template)
    {
        var told = Translate(dispatcher => new PlacementEndedConsumer(dispatcher), Ended(status, hasRun))
            .Should().ContainSingle().Subject;

        told.RecipientUserId.Value.Should().Be(Member);
        new FinancialNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == typeof(PlacementEndedIntegrationEvent).FullName && rule.Audience == told.Audience)
            .Which.TemplateKey.Should().Be(template);
    }

    /// <summary>One that staff ended with what it promoted says so, whether it had started or not (1 Jan 2027).</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Whoever_paid_hears_that_a_placement_ended_with_what_it_promoted(bool hasRun)
    {
        var told = Translate(
                dispatcher => new PlacementEndedConsumer(dispatcher), Ended("Cancelled", hasRun) with { IsForfeited = true })
            .Should().ContainSingle().Subject;

        told.RecipientUserId.Value.Should().Be(Member);
        new FinancialNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule =>
                rule.EventName == typeof(PlacementEndedIntegrationEvent).FullName && rule.Audience == told.Audience)
            .Which.TemplateKey.Should().Be(NotificationTemplateKeys.PlacementForfeited);
    }

    [Fact]
    public void A_placement_that_is_paused_has_not_finished() =>
        Translate(dispatcher => new PlacementEndedConsumer(dispatcher), Ended("Paused", hasRun: true))
            .Should().BeEmpty();

    // ── The catalogue ────────────────────────────────────────────────────

    /// <summary>
    /// <b>Every financial rule names a template that exists.</b> A rule pointing at a template nobody
    /// published logs loudly at dispatch time and sends nothing — a member's payment failure lost to
    /// a typo in a constant. Cheap to assert, and the assertion is the reason the keys are constants.
    /// </summary>
    [Fact]
    public void Every_financial_rule_names_a_template_that_exists()
    {
        var templates = new FinancialNotificationTemplateContributor()
            .GetTemplates().Select(template => template.Key).ToHashSet(StringComparer.Ordinal);

        var referenced = new FinancialNotificationRuleContributor()
            .GetRules().Select(rule => rule.TemplateKey);

        referenced.Should().OnlyContain(key => templates.Contains(key));
    }

    /// <summary>
    /// Every financial rule and template files under <c>billing</c>, except the two that file under
    /// <c>security</c> — and the exception is the decision, not a loophole.
    /// <para>
    /// <b>Amended 10 Nov 2026 for BSEC-007, and the original premise was right until then.</b>
    /// Billing is the category B13 seeded for Financial and which had no traffic for two phases;
    /// every receipt, failure and refund belongs there. What does not belong there is a notice whose
    /// whole purpose is to reach a member who has turned their money messages off. Billing can be
    /// muted. Security is mandatory, and a Critical rule in it overrides every remaining switch —
    /// so a new payout destination and a withdrawal request go there, because the member they are
    /// written for is the one who did not ask for either.
    /// </para>
    /// <para>
    /// Named individually rather than allowed by pattern, so a third one is a decision somebody
    /// writes down instead of a category drifting across a module.
    /// </para>
    /// </summary>
    [Fact]
    public void Every_financial_rule_and_template_files_under_billing_but_for_the_two_security_notices()
    {
        var security = new[]
        {
            NotificationTemplateKeys.PayoutDestinationAdded,
            NotificationTemplateKeys.WithdrawalRequested
        };

        new FinancialNotificationRuleContributor().GetRules()
            .Should().OnlyContain(rule =>
                rule.CategoryKey == NotificationCategoryKeys.Billing
                || (rule.CategoryKey == NotificationCategoryKeys.Security
                    && security.Contains(rule.TemplateKey)));

        new FinancialNotificationTemplateContributor().GetTemplates()
            .Should().OnlyContain(template =>
                template.CategoryKey == NotificationCategoryKeys.Billing
                || (template.CategoryKey == NotificationCategoryKeys.Security
                    && security.Contains(template.Key)));
    }

    /// <summary>
    /// <b>The two security notices are Critical, and that is what makes them arrive.</b>
    /// <para>
    /// Filing them under a mandatory category stops a member muting the category; Critical is what
    /// overrides the member's own channel switches on top of that — <c>AccountMail</c>'s own note
    /// records the rule ("Revocation is not listed because it is Critical, which already overrides
    /// every switch"). Dropped to High, these would route correctly and still not reach the member
    /// an attacker hopes for, and nothing else would fail.
    /// </para>
    /// </summary>
    [Fact]
    public void The_money_security_notices_are_critical_and_go_everywhere()
    {
        var security = new[]
        {
            NotificationTemplateKeys.PayoutDestinationAdded,
            NotificationTemplateKeys.WithdrawalRequested
        };

        var rules = new FinancialNotificationRuleContributor().GetRules()
            .Where(rule => security.Contains(rule.TemplateKey))
            .ToList();

        rules.Should().HaveCount(2, "both notices have a rule, or one of them goes nowhere");

        rules.Should().OnlyContain(rule => rule.Priority == NotificationPriority.Critical);

        rules.Should().OnlyContain(rule =>
            rule.Channels.Contains(NotificationChannelKind.Push)
            && rule.Channels.Contains(NotificationChannelKind.Email)
            && rule.Channels.Contains(NotificationChannelKind.InApp));
    }

    /// <summary>
    /// <b>Every variable a template declares is one some consumer actually supplies.</b> A template
    /// declaring a variable nothing fills renders a message with a hole in it, and the hole appears
    /// on a member's payment receipt rather than in any test that does not check this.
    /// </summary>
    [Fact]
    public void Every_template_variable_is_one_a_consumer_supplies()
    {
        var supplied = SuppliedValueNames();

        var declared = new FinancialNotificationTemplateContributor()
            .GetTemplates()
            .SelectMany(
                template => template.Variables,
                (template, variable) => $"{template.Key}:{variable.Name}");

        declared
            .Where(entry => !supplied.Contains(entry.Split(':')[1], StringComparer.OrdinalIgnoreCase))
            .Should().BeEmpty("a declared variable nothing fills renders a hole in a receipt");
    }

    /// <summary>
    /// <b>Only the rules whose subject repeats set a window, and it is short.</b> A rule with no
    /// window collapses one subject's messages for the platform default (an hour), harmless where
    /// every message has its own subject. The wallet, the refund request and the payer's refund repeat: a
    /// freeze then an unfreeze, a refusal then a new decision after an appeal, a part of a payment then the
    /// rest. Ten minutes on the wallet swallowed the unfreeze (7 Nov 2026) and the hour swallowed the second
    /// part (24 Dec 2026), so those two have none; the refund request has one minute, which collapses a
    /// redelivery and nothing else.
    /// </summary>
    [Fact]
    public void Only_the_rules_whose_subject_repeats_set_a_short_window()
    {
        var windows = new FinancialNotificationRuleContributor()
            .GetRules()
            .Where(rule => rule.DeduplicationWindow is not null)
            .ToDictionary(rule => rule.Key, rule => rule.DeduplicationWindow!.Value);

        windows.Should().BeEquivalentTo(new Dictionary<string, TimeSpan>
        {
            ["billing.wallet.status"] = TimeSpan.Zero,
            ["billing.refund.issued"] = TimeSpan.Zero,
            ["billing.refund-request.decided"] = TimeSpan.FromMinutes(1),
            ["billing.direct-payment.kept"] = TimeSpan.FromMinutes(1)
        });
    }

    // ── Money due process (7 Nov 2026) ───────────────────────────────────

    /// <summary>
    /// The member a refund takes money from is told, with the amount and the reason in words. When
    /// that is a third party, the payer still gets their receipt.
    /// </summary>
    [Fact]
    public void A_refund_tells_the_payee_it_took_money_from()
    {
        var payee = Guid.NewGuid();

        var triggers = Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher), Refund(payeeUserId: payee, reason: "Duplicate"));

        triggers.Select(trigger => trigger.Audience).Should().BeEquivalentTo("payer", "payee");

        var told = triggers.Single(trigger => trigger.Audience == "payee");
        told.RecipientUserId.Value.Should().Be(payee);
        told.Values["amount"].Should().Be("1200.00 NGN");
        told.Values["reasonlabel"].Should().Be("the payment was a duplicate");
        told.SubjectId.Should().NotBe(Subject.ToString(), "each refund is its own withdrawal from the balance");
    }

    /// <summary>
    /// A deposit refund takes the money out of the depositor's own wallet: payer and payee are one
    /// member, who gets one notice saying both things rather than two notices about one refund.
    /// </summary>
    [Fact]
    public void A_deposit_refund_tells_the_depositor_once()
    {
        var triggers = Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher), Refund(payeeUserId: Member, reason: "RequestedByPayer"));

        var told = triggers.Should().ContainSingle().Subject;
        told.Audience.Should().Be("payee");
        told.RecipientUserId.Value.Should().Be(Member);
        told.Values["reasonlabel"].Should().Be("you asked for it back");
        told.Values["returnedto"].Should().Be("the card or account you paid it in from");
    }

    /// <summary>A refund of a purchase debits the platform; there is no member payee to tell.</summary>
    [Fact]
    public void A_purchase_refund_tells_only_the_payer()
    {
        var triggers = Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher), Refund(payeeUserId: null, reason: "Goodwill"));

        triggers.Should().ContainSingle().Which.Audience.Should().Be("payer");
    }

    /// <summary>A refusal reaches the requester with the note and the way to appeal.</summary>
    [Fact]
    public void A_refused_refund_request_tells_the_requester_why_and_how_to_appeal()
    {
        var triggers = Translate(
            dispatcher => new RefundRequestDecidedConsumer(dispatcher),
            Decision("Rejected", "The boost ran for its full seven days."));

        var told = triggers.Should().ContainSingle().Subject;
        told.RecipientUserId.Value.Should().Be(Member);
        told.Audience.Should().Be("requester");
        told.Values["outcome"].Should().Be("turned down");
        told.Values["notetext"].Should().Be("Diaspora's note: The boost ran for its full seven days. ");
        ((string)told.Values["nexttext"]!).Should().Contain("Profile, Appeals");
    }

    [Fact]
    public void An_approved_refund_request_tells_the_requester_the_money_is_coming()
    {
        var triggers = Translate(
            dispatcher => new RefundRequestDecidedConsumer(dispatcher), Decision("Approved", null));

        var told = triggers.Should().ContainSingle().Subject;
        told.Values["outcome"].Should().Be("approved");
        told.Values["notetext"].Should().Be(string.Empty);
        ((string)told.Values["nexttext"]!).Should().Contain("on its way back");
    }

    [Fact]
    public void Anything_but_an_approval_or_a_refusal_is_not_announced()
    {
        Translate(dispatcher => new RefundRequestDecidedConsumer(dispatcher), Decision("Withdrawn", null))
            .Should().BeEmpty();
    }

    /// <summary>
    /// A wallet opening is not news. Every wallet is activated as it is opened, and each one used to
    /// send "Your wallet is now active: no reason was recorded" (found 7 Nov 2026: four at sign-up).
    /// </summary>
    [Fact]
    public void Opening_a_wallet_tells_nobody()
    {
        var opened = Wallet("Personal") with { PreviousStatus = "Pending", Status = "Active", Reason = null };

        Translate(dispatcher => new WalletStatusChangedConsumer(dispatcher), opened).Should().BeEmpty();
    }

    /// <summary>Lifting a freeze is a decision, and the member hears it with the reason.</summary>
    [Fact]
    public void Lifting_a_freeze_tells_the_member_why()
    {
        var lifted = Wallet("Personal") with
        {
            PreviousStatus = "Frozen",
            Status = "Active",
            Reason = "The issuer confirmed both deposits were genuine."
        };

        var told = Translate(dispatcher => new WalletStatusChangedConsumer(dispatcher), lifted)
            .Should().ContainSingle().Subject;

        told.Values["statuslabel"].Should().Be("active");
        told.Values["reason"].Should().Be("The issuer confirmed both deposits were genuine");
    }

    /// <summary>The wallet notice carries the reason without a doubled full stop, and the way to appeal.</summary>
    [Fact]
    public void A_freeze_notice_carries_the_reason_and_the_way_to_appeal()
    {
        var triggers = Translate(
            dispatcher => new WalletStatusChangedConsumer(dispatcher), Wallet("Personal"));

        var told = triggers.Should().ContainSingle().Subject;
        told.Values["statuslabel"].Should().Be("frozen");
        told.Values["reason"].Should().Be("Under review");
        ((string)told.Values["nexttext"]!).Should().Contain("Profile, Appeals");
    }

    /// <summary>The wallet rule is pointed at the template whose push line carries the reason.</summary>
    [Fact]
    public void The_wallet_rule_uses_the_template_with_the_reason_in_the_push_line()
    {
        var rule = new FinancialNotificationRuleContributor().GetRules()
            .Single(candidate => candidate.Key == "billing.wallet.status");

        rule.TemplateKey.Should().Be(NotificationTemplateKeys.WalletStatusChangedWithReason);

        var template = new FinancialNotificationTemplateContributor().GetTemplates()
            .Single(candidate => candidate.Key == rule.TemplateKey);

        template.Localizations.Should().OnlyContain(localization => localization.ShortBody!.Contains("{reason}"));
    }

    /// <summary>
    /// Staff decisions about a member's money reach their mailbox even with email off, which it is by
    /// default. Without this the "email" channel on these rules reached nobody.
    /// </summary>
    [Theory]
    [InlineData("billing.wallet.status")]
    [InlineData("billing.refund.payee")]
    [InlineData("billing.refund-request.decided")]
    [InlineData("billing.direct-payment.asked-back")]
    public void Money_decisions_are_account_mail(string ruleKey) =>
        Diaspora.Modules.Notifications.Application.Dispatch.AccountMail.Covers(ruleKey).Should().BeTrue();

    // ── From one member's wallet into another's (1 Jan 2027) ─────────────

    [Fact]
    public void A_payment_between_two_members_tells_both()
    {
        var payee = Guid.NewGuid();

        var triggers = Translate(dispatcher => new DirectPaymentMadeConsumer(dispatcher), Paid(payee));

        triggers.Select(trigger => (trigger.Audience, trigger.RecipientUserId.Value))
            .Should().BeEquivalentTo([("payee", payee), ("payer", Member)]);
        triggers.Should().OnlyContain(trigger => (string)trigger.Values["amount"]! == "1200.00 NGN"
            && (string)trigger.Values["description"]! == "Bicycle");
    }

    /// <summary>An organisation has no inbox of its own.</summary>
    [Fact]
    public void A_payment_to_nobody_in_particular_is_a_receipt_and_no_more() =>
        Translate(dispatcher => new DirectPaymentMadeConsumer(dispatcher), Paid(payee: null))
            .Should().ContainSingle().Which.Audience.Should().Be("payer");

    [Theory]
    [InlineData(0, 5_000, "5000 XOF")]
    [InlineData(3, 5_000, "5.000 TND")]
    [InlineData(2, 5, "0.05 MUR")]
    public void A_sum_has_as_many_digits_behind_the_point_as_its_currency(int exponent, long minorUnits, string shown)
    {
        var paid = Paid(payee: null) with
        {
            AmountMinorUnits = minorUnits, Exponent = exponent, Currency = shown.Split(' ')[1]
        };

        Translate(dispatcher => new DirectPaymentMadeConsumer(dispatcher), paid)
            .Single().Values["amount"].Should().Be(shown);
    }

    [Theory]
    [InlineData("NotDelivered", "They say that they did not get what they paid for. ")]
    [InlineData("Duplicate", "They say that they paid twice. ")]
    [InlineData("RequestedByPayer", "")]
    public void Whoever_was_paid_hears_that_it_is_asked_back_and_why(string reason, string words)
    {
        var payee = Guid.NewGuid();

        var told = Translate(dispatcher => new RefundRequestedConsumer(dispatcher), AskedBack(payee, reason))
            .Should().ContainSingle().Subject;

        told.RecipientUserId.Value.Should().Be(payee);
        told.Audience.Should().Be("payee");
        told.Values["reasontext"].Should().Be(words);
    }

    /// <summary>Any other payment went to Diaspora, and staff have a list of their own.</summary>
    [Fact]
    public void A_request_about_any_other_payment_tells_nobody() =>
        Translate(dispatcher => new RefundRequestedConsumer(dispatcher), AskedBack(payee: null, "Duplicate"))
            .Should().BeEmpty();

    /// <summary>It is in the wallet, and not on its way to a card.</summary>
    [Fact]
    public void What_comes_back_into_the_wallet_is_told_once_when_the_payee_did_it()
    {
        var told = Translate(
                dispatcher => new RefundIssuedConsumer(dispatcher),
                Refund(payeeUserId: Guid.NewGuid(), reason: "GivenBack") with
                {
                    Purpose = "DirectPayment", Description = "Bicycle", IsGivenBackByPayee = true
                })
            .Should().ContainSingle().Subject;

        told.Audience.Should().Be("payer-wallet");
        told.RecipientUserId.Value.Should().Be(Member);
        told.Values["whotext"].Should().Be("Whoever you paid gave it back to you.");
    }

    [Fact]
    public void What_staff_took_back_is_told_to_both()
    {
        var payee = Guid.NewGuid();

        var triggers = Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher),
            Refund(payeeUserId: payee, reason: "NotDelivered") with { Purpose = "DirectPayment", Description = "Bicycle" });

        triggers.Select(trigger => (trigger.Audience, trigger.RecipientUserId.Value))
            .Should().BeEquivalentTo([("payer-wallet", Member), ("payee", payee)]);
        triggers.Single(trigger => trigger.Audience == "payer-wallet").Values["whotext"]
            .Should().Be("Diaspora had it given back to you.");
        triggers.Select(trigger => trigger.SubjectId).Should().NotContain(
            Subject.ToString(), "two parts of one payment are two things to hear of");
    }

    [Theory]
    [InlineData(120_000, "The money is back in your wallet.")]
    [InlineData(100_050, "1,000.50 NGN is back in your wallet. There was no more left in the wallet that you had paid it into.")]
    public void An_approval_says_how_much_is_back(long refunded, string words) =>
        Translate(
                dispatcher => new RefundRequestDecidedConsumer(dispatcher),
                Decision("Approved", null) with
                {
                    Purpose = "DirectPayment", RefundedMinorUnits = refunded, Exponent = 2, PayeeUserId = Guid.NewGuid()
                })
            .Should().ContainSingle("the refund itself tells whoever was paid").Which.Values["nexttext"].Should().Be(words);

    [Fact]
    public void A_refusal_tells_whoever_was_paid_that_they_keep_it()
    {
        var payee = Guid.NewGuid();

        var triggers = Translate(
            dispatcher => new RefundRequestDecidedConsumer(dispatcher),
            Decision("Rejected", "They have shown that it was handed over.") with
            {
                Purpose = "DirectPayment", PayeeUserId = payee, Description = "Bicycle"
            });

        var told = triggers.Single(trigger => trigger.Audience == "payee");
        told.RecipientUserId.Value.Should().Be(payee);
        told.Values.Values.Should().NotContain(
            value => value is string && ((string)value).Contains("handed over"), "the note is for whoever asked");
        triggers.Should().HaveCount(2);
    }

    /// <summary>A rule that no consumer ever addresses is a notice that nobody gets.</summary>
    [Fact]
    public void Every_rule_about_a_direct_payment_has_somebody_to_tell()
    {
        var payee = Guid.NewGuid();

        var addressed = Translate(dispatcher => new DirectPaymentMadeConsumer(dispatcher), Paid(payee))
            .Concat(Translate(dispatcher => new RefundRequestedConsumer(dispatcher), AskedBack(payee, "Duplicate")))
            .Concat(Translate(
                dispatcher => new RefundIssuedConsumer(dispatcher),
                Refund(payee, "GivenBack") with { Purpose = "DirectPayment", IsGivenBackByPayee = true }))
            .Concat(Translate(
                dispatcher => new RefundRequestDecidedConsumer(dispatcher),
                Decision("Rejected", "They have shown that it was handed over.") with { PayeeUserId = payee }))
            .Select(trigger => (trigger.EventName, trigger.Audience))
            .ToHashSet();

        var rules = new FinancialNotificationRuleContributor().GetRules()
            .Where(rule => rule.Key.StartsWith("billing.direct-payment.", StringComparison.Ordinal))
            .ToList();

        rules.Should().HaveCount(5);
        rules.Should().OnlyContain(rule => addressed.Contains(ValueTuple.Create(rule.EventName, rule.Audience)));
    }

    private static DirectPaymentMadeIntegrationEvent Paid(Guid? payee) =>
        new()
        {
            PaymentIntentId = Subject,
            PayerUserId = Member,
            PayeeUserId = payee,
            AmountMinorUnits = 120_000,
            Currency = "NGN",
            Exponent = 2,
            SubjectType = "MarketplaceListing",
            SubjectId = Guid.NewGuid(),
            Description = "Bicycle",
            PaidAt = Now
        };

    private static RefundRequestedIntegrationEvent AskedBack(Guid? payee, string reason) =>
        new()
        {
            RefundRequestId = Guid.NewGuid(),
            PaymentIntentId = Subject,
            RequestedByUserId = Member,
            AmountMinorUnits = 120_000,
            Currency = "NGN",
            Exponent = 2,
            Reason = reason,
            RequestedAt = Now,
            PayeeUserId = payee,
            Description = "Bicycle"
        };

    // ── Harness ──────────────────────────────────────────────────────────

    /// <summary>
    /// Every value name the nine financial consumers put on a trigger, gathered by running each of
    /// them over a fully populated event. Derived rather than listed, so a consumer that stops
    /// supplying a value fails the template test above rather than this one silently agreeing.
    /// </summary>
    private static HashSet<string> SuppliedValueNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Collect(IEnumerable<NotificationTrigger> triggers)
        {
            foreach (var trigger in triggers)
            {
                foreach (var key in trigger.Values.Keys)
                {
                    names.Add(key);
                }
            }
        }

        Collect(Translate(
            dispatcher => new PaymentFailedConsumer(dispatcher),
            new PaymentFailedIntegrationEvent
            {
                PaymentIntentId = Subject,
                PayerUserId = Member,
                AmountMinorUnits = 120_000,
                Currency = "NGN",
                FailureMessage = "Insufficient funds",
                IsRetryable = true,
                FailedAt = Now
            }));

        // A third-party payee, so both the payer receipt and the payee notice are produced.
        Collect(Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher),
            Refund(payeeUserId: Guid.NewGuid(), reason: "Order cancelled")));

        Collect(Translate(
            dispatcher => new RefundRequestDecidedConsumer(dispatcher),
            Decision("Rejected", "The boost ran for its full seven days.")));

        Collect(Translate(dispatcher => new DirectPaymentMadeConsumer(dispatcher), Paid(Guid.NewGuid())));

        Collect(Translate(
            dispatcher => new RefundRequestedConsumer(dispatcher), AskedBack(Guid.NewGuid(), "Duplicate")));

        Collect(Translate(
            dispatcher => new RefundIssuedConsumer(dispatcher),
            Refund(Guid.NewGuid(), "GivenBack") with { Purpose = "DirectPayment", Description = "Bicycle" }));

        Collect(Translate(
            dispatcher => new SubscriptionActivatedConsumer(dispatcher),
            Subscription(isRenewal: false)));

        Collect(Translate(
            dispatcher => new SubscriptionEndedConsumer(dispatcher),
            new SubscriptionEndedIntegrationEvent
            {
                SubscriptionId = Subject,
                SubscriberUserId = Member,
                PlanCode = "premium-monthly",
                Tier = "Premium",
                Status = "Cancelled",
                EndedAt = Now
            }));

        Collect(Translate(
            dispatcher => new PlacementActivatedConsumer(dispatcher),
            new PlacementActivatedIntegrationEvent
            {
                PlacementId = Subject,
                SubjectType = "MarketplaceListing",
                SubjectId = Guid.NewGuid(),
                Kind = "Boost",
                PurchasedByUserId = Member,
                PriorityWeight = 0.9m,
                ProductCode = "boost-7d",
                StartsAt = Now,
                ActivatedAt = Now
            }));

        Collect(Translate(dispatcher => new PlacementExpiringConsumer(dispatcher), Ending()));

        Collect(Translate(
            dispatcher => new PlacementEndedConsumer(dispatcher),
            new PlacementEndedIntegrationEvent
            {
                PlacementId = Subject,
                SubjectType = "MarketplaceListing",
                SubjectId = Guid.NewGuid(),
                Kind = "Boost",
                Status = "Lapsed",
                PurchasedByUserId = Member,
                EndedAt = Now
            }));

        Collect(Translate(
            dispatcher => new DonationCompletedConsumer(dispatcher),
            Donation(donorUserId: Member, isAnonymous: false)));

        Collect(Translate(
            dispatcher => new CommunityContributionCompletedConsumer(dispatcher),
            Contribution(contributorUserId: Member, pledgeQuantity: 12m, pledgeUnit: "hours")));

        Collect(Translate(
            dispatcher => new WalletStatusChangedConsumer(dispatcher), Wallet("Personal")));

        // BSEC-007, 10 Nov 2026. The two money-security consumers, driven like the rest: the
        // destination notice and the withdrawal request. Adding them here is not bookkeeping — it
        // is what proves their templates have no holes in them, and the withdrawal one also proves
        // the consumer recognises a request by its absent previous status.
        Collect(Translate(
            dispatcher => new PayoutDestinationRegisteredConsumer(dispatcher),
            new PayoutDestinationRegisteredIntegrationEvent
            {
                DestinationId = Subject,
                OwnerUserId = Member,
                Kind = "BankAccount",
                Label = "GTBank •••3421",
                Currency = "NGN",
                Provider = "Flutterwave",
                CountryCode = "NG",
                RegisteredAt = Now
            }));

        Collect(Translate(
            dispatcher => new WithdrawalRequestedConsumer(dispatcher),
            new WithdrawalStatusChangedIntegrationEvent
            {
                WithdrawalId = Subject,
                RequestedByUserId = Member,
                Status = "Requested",

                // Null is what makes it the request rather than a later move, and the consumer
                // yields nothing without it — so a test that set this would collect no names and
                // the template check above would fail on every variable.
                PreviousStatus = null,
                AmountMinorUnits = 120_000,
                FeeMinorUnits = 0,
                Currency = "NGN",
                DestinationLabel = "GTBank •••3421",
                ChangedAt = Now
            }));

        return names;
    }

    private static DonationCompletedIntegrationEvent Donation(
        Guid? donorUserId, bool isAnonymous) =>
        new()
        {
            DonationId = Subject,
            DonorUserId = donorUserId,
            IsAnonymous = isAnonymous,
            BeneficiaryType = "Organization",
            BeneficiaryId = Guid.NewGuid(),
            CauseCode = "lagos-flood-relief",
            AmountMinorUnits = 500_000,
            Currency = "NGN",
            ReceiptReference = "DN-2026-000481",
            CompletedAt = Now
        };

    private static CommunityContributionCompletedIntegrationEvent Contribution(
        Guid? contributorUserId,
        bool isAnonymous = false,
        string kind = "Pledge",
        long? amountMinorUnits = null,
        string? currency = null,
        decimal? pledgeQuantity = null,
        string? pledgeUnit = null) =>
        new()
        {
            ContributionId = Subject,
            FundId = Guid.NewGuid(),
            FundCode = "lagos-flood-relief",
            ContributorUserId = contributorUserId,
            IsAnonymous = isAnonymous,
            Kind = kind,
            AmountMinorUnits = amountMinorUnits,
            Currency = currency,
            PledgeQuantity = pledgeQuantity,
            PledgeUnit = pledgeUnit,
            ReceiptReference = "CN-2026-001204",
            CompletedAt = Now
        };

    private static SubscriptionActivatedIntegrationEvent Subscription(
        bool isRenewal, bool isTrial = false) =>
        new()
        {
            SubscriptionId = Subject,
            SubscriberUserId = Member,
            PlanCode = "premium-monthly",
            Tier = "Premium",
            Status = "Active",
            Interval = "Monthly",
            Entitlements = ["boost", "analytics"],
            IsTrial = isTrial,
            IsRenewal = isRenewal,
            PeriodStartsAt = Now,
            PeriodEndsAt = Now.AddMonths(1),
            ActivatedAt = Now
        };

    private static RefundIssuedIntegrationEvent Refund(Guid? payeeUserId, string reason) =>
        new()
        {
            RefundId = Guid.NewGuid(),
            PaymentIntentId = Subject,
            PayerUserId = Member,
            AmountMinorUnits = 120_000,
            Currency = "NGN",
            IsFullRefund = true,
            Reason = reason,
            IssuedAt = Now,
            PayeeUserId = payeeUserId
        };

    private static RefundRequestDecidedIntegrationEvent Decision(string decision, string? note) =>
        new()
        {
            RefundRequestId = Guid.NewGuid(),
            PaymentIntentId = Subject,
            RequestedByUserId = Member,
            Decision = decision,
            AmountMinorUnits = 120_000,
            Currency = "NGN",
            DecisionNote = note,
            DecidedAt = Now
        };

    private static PlacementExpiringIntegrationEvent Ending() =>
        new()
        {
            PlacementId = Subject,
            PurchasedByUserId = Member,
            SubjectType = "MarketplaceListing",
            SubjectId = Guid.NewGuid(),
            Kind = "Boost",
            ProductCode = "boost-7d",
            AutoRenewEnabled = false,
            EndsAt = Now.AddDays(3),
            LeadDays = 3,
            AnnouncedAt = Now
        };

    private static PlacementEndedIntegrationEvent Ended(string status, bool? hasRun) =>
        new()
        {
            PlacementId = Subject,
            SubjectType = "MarketplaceListing",
            SubjectId = Guid.NewGuid(),
            Kind = "Boost",
            Status = status,
            PurchasedByUserId = Member,
            EndedAt = Now,
            HasRun = hasRun
        };

    private static WalletStatusChangedIntegrationEvent Wallet(string? ownerType) =>
        new()
        {
            WalletId = Subject,
            OwnerId = Member,
            OwnerType = ownerType,
            PreviousStatus = "Active",
            Status = "Frozen",
            Currency = "NGN",
            Reason = "Under review",
            ChangedAt = Now
        };

    /// <summary>
    /// Builds a consumer around a recording dispatcher, runs the event through <c>Handle</c> — the
    /// message-bus entry point — and returns the triggers. Driven through the bus rather than the
    /// translation method so a consumer that produced triggers and failed to dispatch them would
    /// still fail here.
    /// </summary>
    private static IReadOnlyList<NotificationTrigger> Translate<TEvent>(
        Func<INotificationDispatcher, ModuleEventConsumer<TEvent>> build, TEvent integrationEvent)
        where TEvent : Diaspora.Contracts.Events.IIntegrationEvent
    {
        var dispatcher = new RecordingDispatcher();

        build(dispatcher)
            .Handle(
                new IntegrationEventNotification<TEvent>(integrationEvent),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        return dispatcher.Triggers;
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
