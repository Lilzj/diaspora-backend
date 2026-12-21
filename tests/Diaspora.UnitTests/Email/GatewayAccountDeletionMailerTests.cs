using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Validation;
using Diaspora.Email;
using Diaspora.Platform.Operations.Resilience;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Diaspora.UnitTests.Email;

/// <summary>
/// What the account deletion notices say — 21 Dec 2026. Each goes to the account's confirmed address
/// under the security sender with nothing to unsubscribe from, names its date in the house's words,
/// and tells the member how to keep the account while they still can.
/// </summary>
public sealed class GatewayAccountDeletionMailerTests
{
    private static readonly DateTimeOffset DeletesOn = new(2027, 1, 20, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(AccountDeletionNoticeStage.Requested)]
    [InlineData(AccountDeletionNoticeStage.Cancelled)]
    [InlineData(AccountDeletionNoticeStage.Postponed)]
    [InlineData(AccountDeletionNoticeStage.Completed)]
    public async Task Every_notice_goes_to_the_account_with_nothing_to_opt_out_of(AccountDeletionNoticeStage stage)
    {
        var gateway = new CapturingGateway();

        var accepted = await Mailer(gateway).SendNoticeAsync(Notice(stage));

        accepted.Should().BeTrue();
        gateway.Sent!.Recipients.Should().Equal("amara@example.com");
        gateway.Sent.UnsubscribeUrl.Should().BeNull("a notice about the account itself is not something to opt out of");
        gateway.Sent.TextBody.Should().NotContain("{0}").And.NotContain("{1}");
    }

    [Fact]
    public async Task The_request_notice_gives_the_date_in_words_and_says_how_to_keep_the_account()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(AccountDeletionNoticeStage.Requested));

        gateway.Sent!.Subject.Should().Be("Your Diaspora account will be deleted");
        gateway.Sent.TextBody.Should()
            .Contain("it will be deleted on 20 Jan 2027")
            .And.Contain("sign in before then and your account will stay")
            .And.Contain("change your password");
    }

    [Fact]
    public async Task The_postponed_notice_lists_what_is_left_and_the_next_date()
    {
        var gateway = new CapturingGateway();
        var notice = Notice(AccountDeletionNoticeStage.Postponed) with
        {
            Outstanding = ["Your GBP wallet holds 25.00 GBP. Withdraw or spend it first.", "You own Ewe Association."]
        };

        await Mailer(gateway).SendNoticeAsync(notice);

        gateway.Sent!.Subject.Should().Be("We could not delete your Diaspora account yet");
        gateway.Sent.TextBody.Should()
            .Contain("• Your GBP wallet holds 25.00 GBP. Withdraw or spend it first.\n• You own Ewe Association.")
            .And.Contain("we will try again on 20 Jan 2027");
        gateway.Sent.HtmlBody.Should().Contain("• You own Ewe Association.");
    }

    [Fact]
    public async Task The_completed_notice_says_what_was_removed_and_that_nothing_more_will_come()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(AccountDeletionNoticeStage.Completed));

        gateway.Sent!.Subject.Should().Be("Your Diaspora account has been deleted");
        gateway.Sent.TextBody.Should()
            .Contain("name, phone number, email address and photo have been removed")
            .And.Contain("last email we will send to this address");
    }

    [Fact]
    public async Task A_notice_is_written_in_the_members_language()
    {
        var gateway = new CapturingGateway();

        await Mailer(gateway).SendNoticeAsync(Notice(AccountDeletionNoticeStage.Cancelled) with { Language = "fr" });

        gateway.Sent!.Subject.Should().Be("Votre compte Diaspora ne sera pas supprimé");
    }

    [Fact]
    public async Task A_notice_that_should_name_a_date_and_has_none_is_a_mistake_not_an_empty_sentence()
    {
        var send = () => Mailer(new CapturingGateway()).SendNoticeAsync(
            Notice(AccountDeletionNoticeStage.Requested) with { DeletesOn = null });

        await send.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task An_unconfigured_deployment_sends_nothing()
    {
        var gateway = new CapturingGateway();
        var mailer = new GatewayAccountDeletionMailer(
            gateway,
            new StaticOptions(new EmailOptions()),
            new PassThroughResilience(),
            new CatalogueMessages(),
            NullLogger<GatewayAccountDeletionMailer>.Instance);

        mailer.IsConfigured.Should().BeFalse();
        (await mailer.SendNoticeAsync(Notice(AccountDeletionNoticeStage.Requested))).Should().BeFalse();
        gateway.Sent.Should().BeNull();
    }

    private static AccountDeletionNotice Notice(AccountDeletionNoticeStage stage) => new()
    {
        Address = "amara@example.com",
        Stage = stage,
        DeletesOn = DeletesOn,
        Outstanding = stage == AccountDeletionNoticeStage.Postponed ? ["You own Ewe Association."] : [],
        Language = "en"
    };

    private static GatewayAccountDeletionMailer Mailer(CapturingGateway gateway) =>
        new(
            gateway,
            new StaticOptions(new EmailOptions
            {
                From = new EmailSenderIdentity { Address = "hello@diaspora.test", Name = "Diaspora" }
            }),
            new PassThroughResilience(),
            new CatalogueMessages(),
            NullLogger<GatewayAccountDeletionMailer>.Instance);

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
