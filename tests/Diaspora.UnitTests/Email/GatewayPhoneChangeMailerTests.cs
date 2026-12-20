using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Validation;
using Diaspora.Email;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.UnitTests.Common;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.UnitTests.Email;

/// <summary>
/// What the phone-change notices carry — 20 Dec 2026. Both go to the account's email address with
/// the new number masked, and neither carries a link or a code: the code goes by SMS to the new
/// number, and nothing in the mailbox can stand in for it.
/// </summary>
public sealed class GatewayPhoneChangeMailerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private const string Masked = "+44******0456";

    [Theory]
    [InlineData(PhoneChangeNoticeStage.Requested)]
    [InlineData(PhoneChangeNoticeStage.Completed)]
    public async Task A_notice_goes_to_the_account_with_the_number_masked_and_nothing_to_act_on(PhoneChangeNoticeStage stage)
    {
        var gateway = new CapturingGateway();

        var accepted = await Mailer(gateway).SendNoticeAsync(Notice(stage));

        accepted.Should().BeTrue();
        gateway.Sent!.Recipients.Should().Equal("amara@example.com");
        gateway.Sent.TextBody.Should().Contain(Masked);
        gateway.Sent.TextBody.Should().NotContain("+447700900456").And.NotContain("token=");
        gateway.Sent.UnsubscribeUrl.Should().BeNull("a notice about the account itself is not something to opt out of");
    }

    [Fact]
    public async Task The_request_notice_says_how_long_the_change_can_wait_and_what_to_do_if_it_was_not_them()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(PhoneChangeNoticeStage.Requested));

        gateway.Sent!.Subject.Should().Be("A change to your Diaspora phone number was requested");
        gateway.Sent.TextBody.Should().Contain("10 minutes").And.Contain("change or reset your password");
    }

    [Fact]
    public async Task The_completed_notice_says_the_other_devices_were_signed_out()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(PhoneChangeNoticeStage.Completed));

        gateway.Sent!.Subject.Should().Be("Your Diaspora phone number was changed");
        gateway.Sent.TextBody.Should().Contain("every other device was signed out");
    }

    [Fact]
    public async Task A_notice_is_written_in_the_members_language()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(PhoneChangeNoticeStage.Completed) with { Language = "fr" });

        gateway.Sent!.Subject.Should().Be("Votre numéro de téléphone Diaspora a été modifié");
    }

    [Fact]
    public async Task An_unconfigured_deployment_sends_nothing()
    {
        var gateway = new CapturingGateway();
        var mailer = new GatewayPhoneChangeMailer(
            gateway,
            new StaticOptions(new EmailOptions()),
            new PassThroughResilience(),
            new CatalogueMessages(),
            new FakeClock(Now),
            NullLogger<GatewayPhoneChangeMailer>.Instance);

        mailer.IsConfigured.Should().BeFalse();
        (await mailer.SendNoticeAsync(Notice(PhoneChangeNoticeStage.Requested))).Should().BeFalse();
        gateway.Sent.Should().BeNull();
    }

    private static PhoneChangeNotice Notice(PhoneChangeNoticeStage stage) => new()
    {
        Address = "amara@example.com",
        MaskedNewNumber = Masked,
        Stage = stage,
        CodeExpiresAt = Now.AddMinutes(10),
        Language = "en"
    };

    private static GatewayPhoneChangeMailer Mailer(CapturingGateway gateway) =>
        new(
            gateway,
            new StaticOptions(new EmailOptions
            {
                From = new EmailSenderIdentity { Address = "hello@diaspora.test", Name = "Diaspora" }
            }),
            new PassThroughResilience(),
            new CatalogueMessages(),
            new FakeClock(Now),
            NullLogger<GatewayPhoneChangeMailer>.Instance);

    private sealed class CapturingGateway : IEmailGateway
    {
        public OutboundEmail? Sent { get; private set; }

        public string Provider => "test";

        public bool IsConfigured => true;

        public Task<EmailDispatch> SendAsync(OutboundEmail message, CancellationToken cancellationToken = default)
        {
            Sent = message;
            return Task.FromResult(new EmailDispatch("test", "id-1"));
        }
    }

    private sealed class PassThroughResilience : IResilienceExecutor
    {
        public Task<TResult> ExecuteAsync<TResult>(
            string dependency, Func<CancellationToken, Task<TResult>> operation, CancellationToken cancellationToken = default) =>
            operation(cancellationToken);

        public Task ExecuteAsync(
            string dependency, Func<CancellationToken, Task> operation, CancellationToken cancellationToken = default) =>
            operation(cancellationToken);
    }

    private sealed class StaticOptions(EmailOptions value) : IOptionsMonitor<EmailOptions>
    {
        public EmailOptions CurrentValue { get; } = value;

        public EmailOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<EmailOptions, string?> listener) => null;
    }

    private sealed class CatalogueMessages : ILocalizedMessageProvider
    {
        public string GetMessage(string key) => IdentityMessageCatalog.Resolve(key, "en");

        public string GetMessage(string key, params object[] arguments) =>
            string.Format(System.Globalization.CultureInfo.InvariantCulture, GetMessage(key), arguments);

        public string GetFor(string key, string? language) => IdentityMessageCatalog.Resolve(key, language);
    }
}
