using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Notifications.V1;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Notifications.Application.Consumers.Trust;
using Diaspora.Modules.Notifications.Application.Dispatch;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Catalog.Templates;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Diaspora.Modules.Notifications.Infrastructure.DeepLinks;
using Diaspora.Modules.Notifications.Infrastructure.Hosting;
using Diaspora.Modules.Notifications.Infrastructure.Templates;
using Diaspora.Modules.Trust.Domain;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Xunit;

namespace Diaspora.UnitTests.Notifications;

/// <summary>
/// What somebody reads when a check of theirs is approved — 23 Dec 2026.
/// <para>
/// Every approval said "New capabilities are now unlocked on your account". That went to somebody who had typed in
/// the code from a text message, and to a landlord whose company had passed. Only a check on the person does that.
/// </para>
/// <para>
/// Each goes through the consumer, the rule and the template the platform ships with, so a value nothing fills or
/// an audience no rule names fails here. Nothing else would say so.
/// </para>
/// </summary>
public sealed class ApprovedCheckNoticeWordsTests
{
    private const string Verified = "You are verified on Diaspora";

    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private static readonly Guid Check = Guid.NewGuid();
    private static readonly Guid Member = Guid.NewGuid();

    // ── A check on the person ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(VerificationType.Diaspora, "Diaspora")]
    [InlineData(VerificationType.Identity, "identity")]
    [InlineData(VerificationType.Country, "country residency")]
    public void A_check_on_the_person_says_that_they_are_verified(VerificationType kind, string named)
    {
        var message = Approved(kind);

        message.Title.Should().Be(Verified);
        message.Body.Should().Be(
            $"Your {named} verification was approved, and you are a verified member. "
            + "Verified members can post, sell, list homes and advertise jobs.");
        message.Phone.Should().Be($"Your {named} verification was approved.");
    }

    /// <summary>Asked of Trust's own list, so a kind that is added there is held to this from that day.</summary>
    [Fact]
    public void No_other_check_says_so()
    {
        foreach (var kind in Enum.GetValues<VerificationType>())
        {
            (Approved(kind).Title == Verified).Should().Be(kind.VerifiesTheMember(), "that is what {0} proves", kind);
        }
    }

    // ── A phone number and an address ───────────────────────────────────────────────────────────

    [Theory]
    [InlineData(VerificationType.Phone, "Your phone number is confirmed")]
    [InlineData(VerificationType.Email, "Your email address is confirmed")]
    public void A_confirmed_number_or_address_says_just_that(VerificationType kind, string title)
    {
        var message = Approved(kind);

        message.Title.Should().Be(title);
        message.Body.Should().Be(
            "Thank you for confirming it. Your Trust Centre shows your other checks, and what each of them is for.");
        message.Phone.Should().Be("Your Trust Centre shows your other checks.");
    }

    // ── A check on something they run or do ─────────────────────────────────────────────────────

    /// <summary>Trust's own name for a kind is not a word. The last one does not exist yet.</summary>
    [Theory]
    [InlineData("Business", "business")]
    [InlineData("Organization", "organisation")]
    [InlineData("CommunityGuide", "community guide")]
    [InlineData("HousingListing", "housing listing")]
    public void Any_other_check_says_that_it_was_approved_and_no_more(string kind, string named) =>
        Read(kind, verifiesMember: false).Should().Be(new Message(
            "Verification approved", $"Your {named} verification was approved.", Phone: null));

    /// <summary>Published before Trust said which checks verify the person, and delivered after.</summary>
    [Fact]
    public void An_approval_that_does_not_say_whom_it_verifies_claims_nothing()
    {
        Read("Identity", verifiesMember: null).Should().Be(new Message(
            "Verification approved", "Your identity verification was approved.", Phone: null));

        Read("Phone", verifiesMember: null).Title.Should().Be("Your phone number is confirmed");
    }

    // ── In French ───────────────────────────────────────────────────────────────────────────────

    /// <summary>Trust names a kind in English only, so the French does not name it.</summary>
    [Theory]
    [InlineData(
        VerificationType.Identity,
        "Votre compte Diaspora est vérifié",
        "Votre vérification a été approuvée et vous faites partie des membres vérifiés. Les membres vérifiés peuvent "
            + "publier, vendre, proposer des logements et diffuser des offres d'emploi.")]
    [InlineData(
        VerificationType.Phone,
        "Votre numéro de téléphone est confirmé",
        "Merci de l'avoir confirmé. Votre centre de confiance présente vos autres vérifications et explique à quoi "
            + "sert chacune d'elles.")]
    [InlineData(
        VerificationType.Email,
        "Votre adresse e-mail est confirmée",
        "Merci de l'avoir confirmée. Votre centre de confiance présente vos autres vérifications et explique à quoi "
            + "sert chacune d'elles.")]
    [InlineData(VerificationType.Business, "Vérification approuvée", "Votre vérification a été approuvée.")]
    public void Each_has_its_words_in_French(VerificationType kind, string title, string body)
    {
        var message = Approved(kind, language: "fr");

        message.Title.Should().Be(title);
        message.Body.Should().Be(body);
    }

    // ── How they are sent ───────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A result that somebody waits for is emailed as well, even with email switched off. A number or an address that
    /// they have just confirmed themselves is not (owner, 24 Dec 2026).
    /// </summary>
    [Fact]
    public void A_result_is_emailed_and_what_they_have_just_confirmed_is_not()
    {
        string[] confirmed = ["member-phone", "member-email"];

        var rules = new TrustNotificationRuleContributor().GetRules()
            .Where(rule => rule.EventName == typeof(VerificationApprovedIntegrationEvent).FullName)
            .ToList();

        rules.Should().HaveCount(5).And.OnlyHaveUniqueItems(rule => rule.TemplateKey);

        // Production holds the old words under this key, and a template that is there already is never changed.
        rules.Select(rule => rule.TemplateKey).Should().NotContain("trust.verification.approved");

        foreach (var rule in rules)
        {
            var emailed = !confirmed.Contains(rule.Audience);
            NotificationChannelKind[] channels = emailed
                ? [NotificationChannelKind.InApp, NotificationChannelKind.Push, NotificationChannelKind.Email]
                : [NotificationChannelKind.InApp, NotificationChannelKind.Push];

            rule.Priority.Should().Be(NotificationPriority.High, rule.Key);
            rule.Channels.Should().BeEquivalentTo(channels, rule.Key);
            AccountMail.Covers(rule.Key).Should().Be(emailed, rule.Key);
        }
    }

    // ── The harness ─────────────────────────────────────────────────────────────────────────────

    private sealed record Message(string Title, string Body, string? Phone);

    private static Message Approved(VerificationType kind, string language = "en") =>
        Read(kind.ToString(), kind.VerifiesTheMember(), language);

    /// <summary>The one message an approval sends, as the member reads it.</summary>
    private static Message Read(string kind, bool? verifiesMember, string language = "en")
    {
        var dispatcher = Substitute.For<INotificationDispatcher>();
        var triggers = new List<NotificationTrigger>();

        dispatcher.DispatchAsync(Arg.Do<NotificationTrigger>(triggers.Add), Arg.Any<CancellationToken>());

        new VerificationApprovedConsumer(dispatcher)
            .Handle(
                new IntegrationEventNotification<VerificationApprovedIntegrationEvent>(
                    new VerificationApprovedIntegrationEvent
                    {
                        VerificationId = Check,
                        UserId = Member,
                        VerificationType = kind,
                        Partial = false,
                        ApprovedAt = Now,
                        VerifiesMember = verifiesMember
                    }),
                CancellationToken.None)
            .GetAwaiter()
            .GetResult();

        var trigger = triggers.Should().ContainSingle().Subject;

        trigger.RecipientUserId.Value.Should().Be(Member);
        trigger.SubjectId.Should().Be(Check.ToString());

        var rule = new TrustNotificationRuleContributor().GetRules()
            .Should().ContainSingle(rule => rule.EventName == trigger.EventName && rule.Audience == trigger.Audience)
            .Subject;

        var template = new TrustNotificationTemplateContributor().GetTemplates()
            .Should().ContainSingle(template => template.Key == rule.TemplateKey).Subject;

        var rendered = new DefaultTemplateRenderer(new DefaultDeepLinkResolver(), new FakeClock(Now)).Render(
            new TemplateRenderRequest
            {
                Template = new NotificationTemplateSeedAssembler(
                        NullLogger<NotificationTemplateSeedAssembler>.Instance)
                    .Build(template, new FakeGuidGenerator(), Now)!,
                Language = language,
                Values = trigger.Values
            });

        rendered.IsSuccess.Should().BeTrue();
        rendered.Value.Route.Should().Be("/profile/trust-center");

        return new Message(rendered.Value.Title, rendered.Value.Body, rendered.Value.ShortBody);
    }
}
