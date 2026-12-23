using Diaspora.Modules.Notifications.Application.Services;
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Modules.Notifications.Domain.Digests;
using Diaspora.Modules.Notifications.Extensibility.Channels;
using Diaspora.Modules.Notifications.Extensibility.Templates;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Notifications.Application.Digests;

/// <summary>
/// Writes the one push that stands for a whole digest.
/// <para>
/// One message keeps its own words, which say more than "1 new notification" would. Several become how many
/// there are and what the newest one says. Either way it opens the inbox, where all of them are.
/// </para>
/// </summary>
public sealed class DigestPushWriter
{
    private const string InboxRoute = "/notifications";

    private readonly NotificationTemplateCatalog _templates;
    private readonly ITemplateRenderer _renderer;
    private readonly ILogger<DigestPushWriter> _logger;

    public DigestPushWriter(
        NotificationTemplateCatalog templates, ITemplateRenderer renderer, ILogger<DigestPushWriter> logger)
    {
        _templates = templates;
        _renderer = renderer;
        _logger = logger;
    }

    /// <param name="request">What the message that carries the digest would send on its own.</param>
    public async Task<NotificationChannelRequest> WriteAsync(
        NotificationChannelRequest request, NotificationDigest digest, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(digest);

        var toInbox = request with { Route = InboxRoute, Actions = [], IsDigest = true };

        if (digest.TotalCount < 2)
        {
            return toInbox;
        }

        var template = await _templates.FindPublishedAsync(NotificationTemplateKeys.Digest, cancellationToken);

        if (template is null)
        {
            _logger.LogError(
                "Template '{TemplateKey}' is not published, so a digest goes out in the words of its newest message.",
                NotificationTemplateKeys.Digest);

            return toInbox;
        }

        var others = digest.TotalCount - 1;

        var words = _renderer.Render(new TemplateRenderRequest
        {
            Template = template,
            Language = digest.Language,
            Values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["count"] = digest.TotalCount,
                ["newest"] = digest.Entries[0].Title,
                ["others"] = others
            },
            Count = others
        });

        if (words.IsFailure)
        {
            _logger.LogError(
                "Template '{TemplateKey}' could not be filled in: {Error}. A digest goes out in the words of its "
                + "newest message.",
                NotificationTemplateKeys.Digest,
                words.Error.Code);

            return toInbox;
        }

        return toInbox with
        {
            TemplateKey = template.Key,
            CategoryKey = template.CategoryKey,
            Title = words.Value.Title,
            Body = words.Value.Body,
            Language = words.Value.Language,
            Format = words.Value.Format
        };
    }
}
