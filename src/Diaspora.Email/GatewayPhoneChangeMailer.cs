using System.Globalization;
using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Validation;
using Diaspora.Platform.Operations.Resilience;
using Diaspora.Platform.Services.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Diaspora.Email;

/// <summary>
/// Sends the notices a phone number change needs through the configured gateway (Resend), to the
/// account's confirmed email address (20 Dec 2026).
/// <para>
/// Modelled on <see cref="GatewayEmailChangeMailer"/>'s notices to the old address: the new number
/// masked, no link and no code, under the security sender, with no unsubscribe line. These are about
/// the account itself, not something a member can opt out of.
/// </para>
/// </summary>
public sealed class GatewayPhoneChangeMailer : IPhoneChangeMailer
{
    private const string SecurityCategoryKey = "security";

    private readonly IEmailGateway _gateway;
    private readonly IOptionsMonitor<EmailOptions> _options;
    private readonly IResilienceExecutor _resilience;
    private readonly ILocalizedMessageProvider _messages;
    private readonly IClock _clock;
    private readonly ILogger<GatewayPhoneChangeMailer> _logger;

    public GatewayPhoneChangeMailer(
        IEmailGateway gateway,
        IOptionsMonitor<EmailOptions> options,
        IResilienceExecutor resilience,
        ILocalizedMessageProvider messages,
        IClock clock,
        ILogger<GatewayPhoneChangeMailer> logger)
    {
        _gateway = gateway;
        _options = options;
        _resilience = resilience;
        _messages = messages;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>A transport and a sender. Nothing here links anywhere, so no public base URL is needed.</summary>
    public bool IsConfigured => _gateway.IsConfigured && _options.CurrentValue.From.IsConfigured;

    public async Task<bool> SendNoticeAsync(PhoneChangeNotice notice, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notice);

        if (!IsConfigured) return false;

        var (subject, body) = notice.Stage == PhoneChangeNoticeStage.Requested
            ? (Text(IdentityMessageKeys.PhoneChangeRequestedSubject, notice.Language),
                Format(IdentityMessageKeys.PhoneChangeRequestedBody, notice.Language, notice.MaskedNewNumber,
                    Minutes(notice.CodeExpiresAt ?? _clock.UtcNow.AddMinutes(10))))
            : (Text(IdentityMessageKeys.PhoneChangeCompletedSubject, notice.Language),
                Format(IdentityMessageKeys.PhoneChangeCompletedBody, notice.Language, notice.MaskedNewNumber));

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

            // Never the address and never the number.
            _logger.LogInformation(
                "A phone change notice was accepted by {Provider} ({MessageId}).",
                dispatch.Provider, dispatch.ProviderMessageId ?? "no id");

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
            _logger.LogWarning(exception, "{Provider} did not carry a phone change notice.", _gateway.Provider);
            return false;
        }
    }

    /// <summary>Whole minutes, and at least one, as the code's own text message counts them.</summary>
    private int Minutes(DateTimeOffset expiresAt) =>
        Math.Max(1, (int)Math.Ceiling((expiresAt - _clock.UtcNow).TotalMinutes));

    private string Text(string key, string? language) => _messages.GetFor(key, language);

    private string Format(string key, string? language, params object[] arguments) =>
        string.Format(CultureInfo.InvariantCulture, _messages.GetFor(key, language), arguments);
}
