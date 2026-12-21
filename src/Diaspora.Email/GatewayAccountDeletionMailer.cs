using System.Globalization;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Models;
using Diaspora.Application.Identity.Validation;
using Diaspora.Platform.Operations.Resilience;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Email;

/// <summary>
/// Sends the notices an account deletion needs through the configured gateway (Resend), to the
/// account's confirmed email address (21 Dec 2026).
/// <para>
/// Modelled on <see cref="GatewayPhoneChangeMailer"/>: no link and no code, under the security sender,
/// with no unsubscribe line. These are about the account itself, not something a member can opt out
/// of, and the last one goes to an address the account no longer holds.
/// </para>
/// </summary>
public sealed class GatewayAccountDeletionMailer : IAccountDeletionMailer
{
    private const string SecurityCategoryKey = "security";

    private readonly IEmailGateway _gateway;
    private readonly IOptionsMonitor<EmailOptions> _options;
    private readonly IResilienceExecutor _resilience;
    private readonly ILocalizedMessageProvider _messages;
    private readonly ILogger<GatewayAccountDeletionMailer> _logger;

    public GatewayAccountDeletionMailer(
        IEmailGateway gateway,
        IOptionsMonitor<EmailOptions> options,
        IResilienceExecutor resilience,
        ILocalizedMessageProvider messages,
        ILogger<GatewayAccountDeletionMailer> logger)
    {
        _gateway = gateway;
        _options = options;
        _resilience = resilience;
        _messages = messages;
        _logger = logger;
    }

    /// <summary>A transport and a sender. Nothing here links anywhere, so no public base URL is needed.</summary>
    public bool IsConfigured => _gateway.IsConfigured && _options.CurrentValue.From.IsConfigured;

    public async Task<bool> SendNoticeAsync(AccountDeletionNotice notice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notice);

        if (!IsConfigured) return false;

        var (subject, body) = Compose(notice);
        var identity = _options.CurrentValue.SenderFor(SecurityCategoryKey);

        var outbound = new OutboundEmail
        {
            Recipients = [notice.Address],
            Subject = subject,
            TextBody = EmailLayout.Text(subject, body),
            HtmlBody = EmailLayout.Html(subject, body),
            FromAddress = identity.Address,
            FromName = identity.Name,
            UnsubscribeUrl = null
        };

        try
        {
            var dispatch = await _resilience.ExecuteAsync(
                EmailDependencies.For(_gateway.Provider),
                token => _gateway.SendAsync(outbound, token),
                cancellationToken).ConfigureAwait(false);

            // Never the address.
            _logger.LogInformation(
                "An account deletion notice ({Stage}) was accepted by {Provider} ({MessageId}).",
                notice.Stage, dispatch.Provider, dispatch.ProviderMessageId ?? "no id");

            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is EmailPermanentException
                                              or EmailTransientException
                                              or CircuitOpenException)
        {
            _logger.LogWarning(exception, "{Provider} did not carry an account deletion notice.", _gateway.Provider);
            return false;
        }
    }

    private (string Subject, string Body) Compose(AccountDeletionNotice notice) => notice.Stage switch
    {
        AccountDeletionNoticeStage.Requested =>
            (Text(IdentityMessageKeys.AccountDeletionRequestedSubject, notice.Language),
                Format(IdentityMessageKeys.AccountDeletionRequestedBody, notice.Language, Day(notice))),

        AccountDeletionNoticeStage.Cancelled =>
            (Text(IdentityMessageKeys.AccountDeletionCancelledSubject, notice.Language),
                Text(IdentityMessageKeys.AccountDeletionCancelledBody, notice.Language)),

        AccountDeletionNoticeStage.Postponed =>
            (Text(IdentityMessageKeys.AccountDeletionPostponedSubject, notice.Language),
                Format(IdentityMessageKeys.AccountDeletionPostponedBody, notice.Language,
                    string.Join("\n", notice.Outstanding.Select(item => "• " + item)), Day(notice))),

        AccountDeletionNoticeStage.Completed =>
            (Text(IdentityMessageKeys.AccountDeletionCompletedSubject, notice.Language),
                Text(IdentityMessageKeys.AccountDeletionCompletedBody, notice.Language)),

        _ => throw new ArgumentOutOfRangeException(nameof(notice), notice.Stage, "Not a deletion notice.")
    };

    /// <summary>The day the notice names, in the house's words. Only the two that name one call this.</summary>
    private static string Day(AccountDeletionNotice notice) =>
        notice.DeletesOn is { } day
            ? AccountDeletionWords.Day(day)
            : throw new ArgumentException($"A {notice.Stage} notice names the day the account is deleted.", nameof(notice));

    private string Text(string key, string? language) => _messages.GetFor(key, language);

    private string Format(string key, string? language, params object[] arguments) =>
        string.Format(CultureInfo.InvariantCulture, _messages.GetFor(key, language), arguments);
}
