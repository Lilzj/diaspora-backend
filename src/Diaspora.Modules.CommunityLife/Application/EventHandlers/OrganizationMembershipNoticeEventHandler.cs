using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Memberships;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.CommunityLife.Application.EventHandlers;

/// <summary>
/// Tells the people a membership step concerns: whoever can answer a request, whoever was declined, and
/// whoever was invited (22 Dec 2026). Until then nobody was told of any of them.
/// <para>
/// <b>Apart from <see cref="OrganizationMembershipStatusChangedEventHandler"/></b>, which settles the
/// counters and publishes what other modules may know. Joining, leaving and lapsing are told from there.
/// </para>
/// </summary>
public sealed class OrganizationMembershipNoticeEventHandler
    : DomainEventHandler<OrganizationMembershipStatusChangedDomainEvent>
{
    /// <summary>
    /// How many people one request is told to, longest-standing first. An organization may appoint any
    /// number of administrators, and each notice is written while the person who asked waits.
    /// </summary>
    private const int MaxAdministratorsTold = 20;

    /// <summary>
    /// How long somebody who took a request back is not news when they ask again (owner, 24 Dec 2026). The rule
    /// for a request that is not the first counts the same day, so one person who asks over and over comes to
    /// one notice a day.
    /// </summary>
    private static readonly TimeSpan AskingAgain = TimeSpan.FromDays(1);

    private readonly CommunityLifeIntegrationEventRelay _relay;
    private readonly IOrganizationRepository _organizations;
    private readonly IOrganizationMembershipRepository _memberships;
    private readonly IOrganizationMembershipAudience _audience;
    private readonly ILogger<OrganizationMembershipNoticeEventHandler> _logger;

    public OrganizationMembershipNoticeEventHandler(
        CommunityLifeIntegrationEventRelay relay,
        IOrganizationRepository organizations,
        IOrganizationMembershipRepository memberships,
        IOrganizationMembershipAudience audience,
        ILogger<OrganizationMembershipNoticeEventHandler> logger)
    {
        _relay = relay;
        _organizations = organizations;
        _memberships = memberships;
        _audience = audience;
        _logger = logger;
    }

    protected override Task HandleAsync(
        OrganizationMembershipStatusChangedDomainEvent domainEvent,
        CancellationToken cancellationToken) => domainEvent switch
        {
            { CurrentStatus: MembershipStatus.Requested } =>
                TellWhoCanAnswerAsync(domainEvent, cancellationToken),

            // Rejected is also how an invitation ends when the person invited says no. They know that.
            { CurrentStatus: MembershipStatus.Rejected, PreviousStatus: MembershipStatus.Requested } =>
                TellWhoAskedAsync(domainEvent, cancellationToken),

            { CurrentStatus: MembershipStatus.Invited } =>
                TellWhoIsInvitedAsync(domainEvent, cancellationToken),

            _ => Task.CompletedTask
        };

    /// <summary>Administrators and owners: they read who is waiting, and the answer is theirs.</summary>
    private async Task TellWhoCanAnswerAsync(
        OrganizationMembershipStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        var organization = await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken);

        if (organization is null)
        {
            return;
        }

        var administrators = await _audience.ListByRoleAsync(
            organization.Id, MembershipRole.Administrator, cancellationToken);

        if (administrators.Count > MaxAdministratorsTold)
        {
            _logger.LogInformation(
                "Organization {OrganizationId} has {AdministratorCount} administrators. The first {Told} were told that somebody is waiting to join.",
                organization.Id.Value,
                administrators.Count,
                MaxAdministratorsTold);
        }

        // This runs after the request is saved, so it counts itself.
        var counts = await _memberships.CountByStatusAsync(organization.Id, cancellationToken);
        var waiting = counts.GetValueOrDefault(MembershipStatus.Requested);

        await _relay.PublishRequestWaitingAsync(
            organization,
            [.. administrators.Take(MaxAdministratorsTold)],
            waiting,
            isFirst: waiting <= 1 && !await IsAskingAgainAsync(domainEvent, cancellationToken),
            domainEvent.ChangedAt,
            cancellationToken);
    }

    /// <summary>
    /// Whether they took a request back here less than a day ago. The first to wait is told about every time,
    /// because whoever waited before has been answered. Nobody has answered this one.
    /// </summary>
    private async Task<bool> IsAskingAgainAsync(
        OrganizationMembershipStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken) =>
        domainEvent.PreviousStatus == MembershipStatus.Left
        && await _memberships.GetAsync(domainEvent.MembershipId, cancellationToken) is { } membership
        && membership.AsksAgainWithin(AskingAgain);

    private async Task TellWhoAskedAsync(
        OrganizationMembershipStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        if (await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken) is { } organization)
        {
            await _relay.PublishRequestDeclinedAsync(domainEvent, organization, cancellationToken);
        }
    }

    /// <summary>
    /// Only while the organization is running. Nobody outside can open a draft, or one that staff have
    /// hidden, so its invitation would lead nowhere, and the notice would still carry whatever name
    /// somebody had given it.
    /// <para>
    /// One that is closed to requests can still invite somebody by name, and they can still say yes, so
    /// this does not ask <see cref="Organization.AcceptsMembership"/>.
    /// </para>
    /// </summary>
    private async Task TellWhoIsInvitedAsync(
        OrganizationMembershipStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        var organization = await _organizations.GetAsync(domainEvent.OrganizationId, cancellationToken);

        if (organization is null
            || !OrganizationStatusTransitions.IsDiscoverable(organization.Status)
            || organization.ModerationState is CommunityLifeModerationState.Hidden
                or CommunityLifeModerationState.Suspended)
        {
            _logger.LogInformation(
                "Nobody was told of an invitation to organization {OrganizationId}, which is not running.",
                domainEvent.OrganizationId.Value);

            return;
        }

        // The role on offer is the one the membership has now.
        var membership = await _memberships.GetAsync(domainEvent.MembershipId, cancellationToken);

        await _relay.PublishInvitationSentAsync(
            domainEvent, organization, membership?.Role ?? domainEvent.Role, cancellationToken);
    }
}
