using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Automation.V1.Events;
using Diaspora.Modules.Automation.Catalog;
using Diaspora.Modules.Automation.Domain.Enums;
using Diaspora.Modules.Automation.Domain.Identifiers;
using Diaspora.Modules.Automation.Domain.Repositories;
using Diaspora.Modules.Automation.Extensibility.Scopes;
using Diaspora.Platform.Messaging;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Automation.Application.Consumers;

/// <summary>
/// Tells the people who can put it right that an automation has stopped — 22 Dec 2026.
/// <para>
/// The engine has published this fact since it was written, and nothing read it. A community's
/// automation stopped when whoever it ran as left, and nobody in the community was told.
/// </para>
/// <para>
/// <b>Who is told is read now, not remembered.</b> It stopped because one person lost the role, so the
/// people to tell are whoever holds it today, and only the module that owns the scope knows them. Any
/// one of them can turn it on, and it then runs as them.
/// </para>
/// <para>
/// <b>One request each, through the contract every other automation message uses</b>, so B13 still
/// decides how it is delivered. The stop's own identifier is the subject: a fact delivered twice is one
/// message, and the next stop is another.
/// </para>
/// </summary>
public sealed class AutomationNeedsAttentionConsumer
    : IntegrationEventHandler<AutomationNeedsAttentionIntegrationEvent>
{
    private readonly IAutomationRepository _automations;
    private readonly AutomationScopeAuthorityResolver _scopes;
    private readonly IIntegrationEventPublisher _publisher;
    private readonly ILogger<AutomationNeedsAttentionConsumer> _logger;

    public AutomationNeedsAttentionConsumer(
        IAutomationRepository automations,
        AutomationScopeAuthorityResolver scopes,
        IIntegrationEventPublisher publisher,
        ILogger<AutomationNeedsAttentionConsumer> logger)
    {
        _automations = automations;
        _scopes = scopes;
        _publisher = publisher;
        _logger = logger;
    }

    protected override async Task HandleAsync(
        AutomationNeedsAttentionIntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var automation = await _automations.GetAsync(
            AutomationId.From(integrationEvent.AutomationId), cancellationToken);

        if (automation?.Status is not (AutomationStatus.Disabled or AutomationStatus.NeedsAttention))
        {
            // Deleted, or somebody has already dealt with it. Either way there is nothing left to ask.
            return;
        }

        var people = await _scopes.For(automation.OwnerKind)
            .ListAdministratorsAsync(automation.OwnerKind, automation.OwnerId, cancellationToken);

        if (people.Count == 0)
        {
            _logger.LogInformation(
                "AutomationDefinition {AutomationId} stopped, and nobody runs its {OwnerKind} to be told.",
                automation.Id.Value,
                automation.OwnerKind);

            return;
        }

        var isAGroups = automation.BelongsToAGroup();

        foreach (var person in people)
        {
            await _publisher.PublishAsync(
                new AutomationDeliveryRequestedIntegrationEvent
                {
                    AutomationId = automation.Id.Value,

                    // Not something a run sent, so there is no run to settle and no receipt to ask for.
                    RunId = Guid.Empty,
                    ActionId = integrationEvent.EventId,
                    RequiresSettlementReceipt = false,

                    RecipientUserId = person.Value,
                    Audience = isAGroups
                        ? AutomationNotificationKeys.StoppedAudience
                        : AutomationNotificationKeys.OwnStoppedAudience,
                    AutomationName = automation.Name,
                    Summary = integrationEvent.Reason,
                    ScopeName = isAGroups ? automation.OwnerLabel : null,
                    OccurredAt = integrationEvent.OccurredAt
                },
                cancellationToken);
        }
    }
}
