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

    /// <summary>
    /// Administrators and owners. A moderator may answer a request too, but cannot read who is waiting,
    /// so the notice would lead them to a list they are refused.
    /// </summary>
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

        // This runs after the request is saved, so it counts itself. Nobody can take a request back, so
        // when one is the first again, somebody here has answered those before it.
        var counts = await _memberships.CountByStatusAsync(organization.Id, cancellationToken);
        var waiting = counts.GetValueOrDefault(MembershipStatus.Requested);

        await _relay.PublishRequestWaitingAsync(
            organization,
            [.. administrators.Take(MaxAdministratorsTold)],
            waiting,
            isFirst: waiting <= 1,
            domainEvent.ChangedAt,
            cancellationToken);
    }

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

        // Not the role on the event. Somebody who is invited back has the role they left with until just
        // after the move that raised it, and is offered another.
        var membership = await _memberships.GetAsync(domainEvent.MembershipId, cancellationToken);

        await _relay.PublishInvitationSentAsync(
            domainEvent, organization, membership?.Role ?? domainEvent.Role, cancellationToken);
    }
}
