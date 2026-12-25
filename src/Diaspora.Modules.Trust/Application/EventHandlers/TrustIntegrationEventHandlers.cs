using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Modules.Trust.Application.Services;
using Diaspora.Modules.Trust.Domain;
using Diaspora.Modules.Trust.Domain.Events;
using Diaspora.Modules.Trust.Observability;
using Diaspora.Modules.Trust.Persistence;
using Diaspora.Platform.Messaging;
using Microsoft.Extensions.Logging;

namespace Diaspora.Modules.Trust.Application.EventHandlers;

/// <summary>
/// Translates the module's domain events into published integration events, and — where
/// ADR-002 requires it — into a trust decision sent to Identity.
/// <para>
/// The translation layer is the point. A domain event carries the module's own types and is
/// free to change; an integration event is a frozen contract other services parse. Keeping
/// them separate means a refactor inside Trust cannot silently break a consumer, and it is
/// where the future outbox will sit: every outbound message already passes through exactly
/// these handlers.
/// </para>
/// <para>
/// <b>B1.2 changed how these publish, and nothing else.</b> Every handler below used to hand its
/// integration event to <c>IDomainEventDispatcher</c> — legal only because <c>IntegrationEvent</c>
/// derived from <c>DomainEvent</c>, and the reason B1.1 could not simply intercept the publisher
/// port. Trust alone accounted for most of the platform's published contracts taking that route.
/// The events, their payloads and their ordering are unchanged; they now travel through
/// <see cref="IIntegrationEventPublisher"/>, which is the same outbox row by a route the compiler
/// can check.
/// </para>
/// <para>
/// <b>On failure.</b> These run after the aggregate is saved, and publishing no longer means
/// running consumers — it means writing a row into the transaction that is already open. It
/// therefore fails only if the event cannot be serialized or is oversized, both defects in the
/// event itself, and both better as a rolled-back decision than as a decision committed with its
/// announcement lost. The B1.1 gap this comment used to name — a publish failure silently
/// dropping a verification decision — was closed by the outbox and is not reintroduced here.
/// </para>
/// </summary>
public sealed class VerificationSubmittedEventHandler
    : DomainEventHandler<VerificationSubmittedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;
    private readonly ILogger<VerificationSubmittedEventHandler> _logger;

    public VerificationSubmittedEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications,
        ILogger<VerificationSubmittedEventHandler> logger)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
        _logger = logger;
    }

    protected override async Task HandleAsync(
        VerificationSubmittedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new VerificationSubmittedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),
                Nationality = domainEvent.Nationality,
                ResidenceCountry = domainEvent.ResidenceCountry,
                TargetCountry = domainEvent.TargetCountry,
                SubmittedAt = domainEvent.At,
                ResidencyRestsOn = await _verifications.FindOtherCountryCheckAsync(domainEvent, cancellationToken)
            },
            cancellationToken);

        // Only the types that gate community access move the member's Identity state. A
        // professional credential going to review should not put someone's whole account
        // into PendingVerification.
        //
        // Nor does an answer to a reviewer (23 Dec 2026). The account moved when the check was sent, and another
        // check may have verified the member since, or restricted them.
        if (domainEvent.Type.VerifiesTheMember() && !domainEvent.IsAnswer)
        {
            // Submitted, not UnderReview: nobody has picked it up yet, the request row says
            // Pending, and VerificationUnderReview is not reachable from LimitedAccess anyway.
            // Publishing the wrong rung is how this moved nobody for as long as it existed.
            await _decisions.PublishAsync(
                domainEvent.UserId,
                TrustDecisionOutcome.Submitted,
                $"{domainEvent.Type} verification submitted.",
                "trust-engine",
                cancellationToken);
        }

        _logger.LogInformation(
            "Verification {VerificationId} ({Type}) {Step} by {UserId}.",
            domainEvent.RequestId.Value,
            domainEvent.Type,
            domainEvent.IsAnswer ? "answered" : "submitted",
            domainEvent.UserId.Value);
    }
}

/// <summary>
/// Publishes an approval, tells Identity to grant, and raises the derived
/// contributor/guide/organisation events other modules subscribe to.
/// </summary>
public sealed class VerificationApprovedEventHandler
    : DomainEventHandler<VerificationApprovedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;

    public VerificationApprovedEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
    }

    protected override async Task HandleAsync(
        VerificationApprovedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new VerificationApprovedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),
                TargetCountry = domainEvent.TargetCountry,
                Partial = false,
                ExpiresAt = domainEvent.ExpiresAt,
                ApprovedAt = domainEvent.At,
                VerifiesMember = domainEvent.Type.VerifiesTheMember(),
                SubjectId = domainEvent.SubjectId,
                ResidencyRestsOn = await _verifications.FindLongerCountryCheckAsync(domainEvent, cancellationToken)
            },
            cancellationToken);

        // The narrower events, so a consumer interested only in "someone became a guide" does
        // not have to inspect every approval's type.
        switch (domainEvent.Type)
        {
            case VerificationType.Contributor:
                await _events.PublishAsync(
                    new ContributorApprovedIntegrationEvent
                    {
                        UserId = domainEvent.UserId.Value,
                        CountryCode = domainEvent.TargetCountry,
                        ApprovedAt = domainEvent.At
                    },
                    cancellationToken);
                break;

            case VerificationType.CommunityGuide:
                await _events.PublishAsync(
                    new GuideApprovedIntegrationEvent
                    {
                        UserId = domainEvent.UserId.Value,
                        CountryCode = domainEvent.TargetCountry,
                        ApprovedAt = domainEvent.At
                    },
                    cancellationToken);
                break;

            case VerificationType.Organization:
                await _events.PublishAsync(
                    new OrganizationVerifiedIntegrationEvent
                    {
                        UserId = domainEvent.UserId.Value,
                        VerificationId = domainEvent.RequestId.Value,

                        // B3.0.1. Its two siblings above already carried the country; this one
                        // did not, for no reason a reader could reconstruct.
                        CountryCode = domainEvent.TargetCountry,
                        VerifiedAt = domainEvent.At
                    },
                    cancellationToken);
                break;
        }

        if (domainEvent.Type.VerifiesTheMember())
        {
            await _decisions.PublishAsync(
                domainEvent.UserId,
                TrustDecisionOutcome.Granted,
                $"{domainEvent.Type} verification approved.",
                "trust-engine",
                cancellationToken);
        }
    }
}

/// <summary>
/// Publishes that part of a claim was approved, and ends the wait of a member who asked about themselves.
/// <para>
/// It goes out as an approval with <see cref="VerificationApprovedIntegrationEvent.Partial"/> set, which is what
/// that field has always been for. The narrower events stay home: nobody became a guide, a contributor or a
/// verified organisation.
/// </para>
/// </summary>
public sealed class VerificationPartiallyApprovedEventHandler
    : DomainEventHandler<VerificationPartiallyApprovedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;

    public VerificationPartiallyApprovedEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
    }

    protected override async Task HandleAsync(
        VerificationPartiallyApprovedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new VerificationApprovedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),
                TargetCountry = domainEvent.TargetCountry,
                Partial = true,
                Details = domainEvent.Details,
                ApprovedAt = domainEvent.At,
                VerifiesMember = false,
                SubjectId = domainEvent.SubjectId,
                ResidencyRestsOn = await _verifications.FindOtherCountryCheckAsync(domainEvent, cancellationToken)
            },
            cancellationToken);

        if (domainEvent.Type.VerifiesTheMember())
        {
            await _decisions.PublishAsync(
                domainEvent.UserId,
                TrustDecisionOutcome.Unchanged,
                domainEvent.Details,
                "trust-engine",
                cancellationToken);
        }
    }
}

public sealed class VerificationRejectedEventHandler
    : DomainEventHandler<VerificationRejectedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;

    public VerificationRejectedEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
    }

    protected override async Task HandleAsync(
        VerificationRejectedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new VerificationRejectedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),

                // B3.0.1. Null for every type but Country, because that is the only claim that
                // names a community — not because the value was unavailable.
                TargetCountry = domainEvent.TargetCountry,
                ReasonCode = domainEvent.Reason.ToString(),
                Details = domainEvent.Details,
                RejectedAt = domainEvent.At,
                SubjectId = domainEvent.SubjectId,
                ResidencyRestsOn = await _verifications.FindOtherCountryCheckAsync(domainEvent, cancellationToken)
            },
            cancellationToken);

        if (domainEvent.Type.VerifiesTheMember())
        {
            // Sent even while another check verifies them, which a withdrawal and a lapse are not: somebody who
            // asked again is waiting for this answer. It is only not a reason to take anything from them.
            var verifiedByAnother = await _verifications.IsVerifiedByAnotherAsync(
                domainEvent.UserId, domainEvent.RequestId, domainEvent.At, cancellationToken);

            await _decisions.PublishAsync(
                domainEvent.UserId,
                verifiedByAnother ? TrustDecisionOutcome.Unchanged : TrustDecisionOutcome.Rejected,
                domainEvent.Details ?? $"{domainEvent.Type} verification rejected.",
                "trust-engine",
                cancellationToken);
        }
    }
}

public sealed class VerificationExpiredEventHandler
    : DomainEventHandler<VerificationExpiredDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;

    public VerificationExpiredEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
    }

    protected override async Task HandleAsync(
        VerificationExpiredDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new VerificationExpiredIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),

                // B3.0.1. A consumer could already match this lapse to a country by the
                // verification id it recorded at approval — but only if it saw the approval.
                TargetCountry = domainEvent.TargetCountry,
                ExpiredAt = domainEvent.At,
                SubjectId = domainEvent.SubjectId,
                ResidencyRestsOn = await _verifications.FindOtherCountryCheckAsync(domainEvent, cancellationToken)
            },
            cancellationToken);

        // A lapse revokes rather than rejects. The distinction matters to Identity: a member
        // whose permit expired has not been refused, and should be able to re-verify without
        // the account history of a rejection. Like a withdrawal, it ends nothing while another check
        // verifies them.
        if (domainEvent.Type.VerifiesTheMember()
            && !await _verifications.IsVerifiedByAnotherAsync(
                domainEvent.UserId, domainEvent.RequestId, domainEvent.At, cancellationToken))
        {
            await _decisions.PublishAsync(
                domainEvent.UserId,
                TrustDecisionOutcome.Revoked,
                $"{domainEvent.Type} verification expired.",
                "trust-engine",
                cancellationToken);
        }
    }
}

public sealed class VerificationRevokedEventHandler
    : DomainEventHandler<VerificationRevokedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;
    private readonly ITrustDecisionPublisher _decisions;
    private readonly IVerificationRequestRepository _verifications;

    public VerificationRevokedEventHandler(
        IIntegrationEventPublisher events,
        ITrustDecisionPublisher decisions,
        IVerificationRequestRepository verifications)
    {
        _events = events;
        _decisions = decisions;
        _verifications = verifications;
    }

    protected override async Task HandleAsync(
        VerificationRevokedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        // Withdrawing a check on a business, a home or an organisation says nothing about the person who asked
        // for it, and neither does losing one of two that verify them, or one that never gave them anything.
        var ended = !domainEvent.Partial
            && domainEvent.Type.VerifiesTheMember()
            && !await _verifications.IsVerifiedByAnotherAsync(
                domainEvent.UserId, domainEvent.RequestId, domainEvent.At, cancellationToken);

        await _events.PublishAsync(
            new VerificationRevokedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),

                // B3.0.1, for the same reason as the expiry above.
                TargetCountry = domainEvent.TargetCountry,
                Reason = domainEvent.Reason,
                RevokedAt = domainEvent.At,
                Partial = domainEvent.Partial,

                // Carried because no consumer could work it out: they see the kind of check, and not
                // whether another one still verifies the member.
                EndedMemberVerification = ended,

                // Part of a check proved no residency, so none can move to another check.
                ResidencyRestsOn = domainEvent.Partial || ended
                    ? null
                    : await _verifications.FindOtherCountryCheckAsync(domainEvent, cancellationToken),
                SubjectId = domainEvent.SubjectId
            },
            cancellationToken);

        if (ended)
        {
            await _decisions.PublishAsync(
                domainEvent.UserId,
                TrustDecisionOutcome.Revoked,
                domainEvent.Reason,
                "trust-engine",
                cancellationToken);
        }
    }
}

public sealed class TrustLevelChangedEventHandler : DomainEventHandler<TrustLevelChangedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public TrustLevelChangedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override async Task HandleAsync(
        TrustLevelChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new TrustLevelChangedIntegrationEvent
            {
                UserId = domainEvent.UserId.Value,
                PreviousLevel = domainEvent.From.ToString(),
                CurrentLevel = domainEvent.To.ToString(),
                // Carried alongside so a consumer that only cares about the coarse ladder
                // does not need to know the module's finer one.
                PlatformTrustLevel = TrustEngineService.ToPlatformLevel(domainEvent.To).ToString(),
                Reason = domainEvent.Reason,
                ChangedAt = domainEvent.At
            },
            cancellationToken);

        TrustTelemetrySource.TrustLevelChanges.Add(
            1,
            new KeyValuePair<string, object?>(
                "direction", domainEvent.To > domainEvent.From ? "up" : "down"));
    }
}

public sealed class BadgeAwardedEventHandler : DomainEventHandler<BadgeAwardedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public BadgeAwardedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override async Task HandleAsync(
        BadgeAwardedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new BadgeAwardedIntegrationEvent
            {
                UserId = domainEvent.UserId.Value,
                Badge = domainEvent.Badge.ToString(),
                CountryCode = domainEvent.CountryCode,
                AwardedAt = domainEvent.At
            },
            cancellationToken);

        TrustTelemetrySource.BadgesAwarded.Add(
            1, new KeyValuePair<string, object?>("badge", domainEvent.Badge.ToString()));
    }
}

public sealed class BadgeRevokedEventHandler : DomainEventHandler<BadgeRevokedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public BadgeRevokedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        BadgeRevokedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new BadgeRevokedIntegrationEvent
            {
                UserId = domainEvent.UserId.Value,
                Badge = domainEvent.Badge.ToString(),
                CountryCode = domainEvent.CountryCode,
                Reason = domainEvent.Reason,
                RevokedAt = domainEvent.At
            },
            cancellationToken);
    }
}

public sealed class ReputationLevelChangedEventHandler
    : DomainEventHandler<ReputationLevelChangedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public ReputationLevelChangedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        ReputationLevelChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new ReputationLevelChangedIntegrationEvent
            {
                UserId = domainEvent.UserId.Value,
                PreviousLevel = domainEvent.From.ToString(),
                CurrentLevel = domainEvent.To.ToString(),
                CombinedScore = domainEvent.CombinedScore,
                ChangedAt = domainEvent.At
            },
            cancellationToken);
    }
}

public sealed class AppealSubmittedEventHandler : DomainEventHandler<AppealSubmittedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public AppealSubmittedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        AppealSubmittedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new AppealSubmittedIntegrationEvent
            {
                AppealId = domainEvent.AppealId.Value,
                UserId = domainEvent.UserId.Value,
                AppealType = domainEvent.Type.ToString(),
                TargetId = domainEvent.TargetId,
                SubmittedAt = domainEvent.At
            },
            cancellationToken);
    }
}

public sealed class AppealApprovedEventHandler : DomainEventHandler<AppealApprovedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public AppealApprovedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        AppealApprovedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new AppealApprovedIntegrationEvent
            {
                AppealId = domainEvent.AppealId.Value,
                UserId = domainEvent.UserId.Value,
                AppealType = domainEvent.Type.ToString(),
                TargetId = domainEvent.TargetId,
                Explanation = domainEvent.Explanation,
                DecidedAt = domainEvent.At,
                DecidedByUserId = domainEvent.DecidedBy?.Value
            },
            cancellationToken);
    }
}

public sealed class AppealRejectedEventHandler : DomainEventHandler<AppealRejectedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public AppealRejectedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        AppealRejectedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new AppealRejectedIntegrationEvent
            {
                AppealId = domainEvent.AppealId.Value,
                UserId = domainEvent.UserId.Value,
                AppealType = domainEvent.Type.ToString(),
                TargetId = domainEvent.TargetId,
                Explanation = domainEvent.Explanation,
                DecidedAt = domainEvent.At
            },
            cancellationToken);
    }
}

/// <summary>
/// Tells the platform a moderation decision took effect (7 Nov 2026): the owner hears it with the
/// reason and how to appeal, reporters hear the outcome, the owning module resolves its reports and
/// paid placements pause or resume.
/// <para>
/// Replaces the decision event that carried no reason and no owner, which only Guides listened to,
/// and on which every hide failed for want of the reason it required.
/// </para>
/// </summary>
public sealed class ModerationActionTakenEventHandler
    : DomainEventHandler<ModerationActionTakenDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public ModerationActionTakenEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        ModerationActionTakenDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (!Guid.TryParse(domainEvent.ContentId, out var contentId))
        {
            return Task.CompletedTask;
        }

        return _events.PublishAsync(
            new Diaspora.Contracts.Moderation.V1.Events.ModerationActionTakenIntegrationEvent
            {
                CaseId = domainEvent.ItemId.Value,
                DecisionId = domainEvent.DecisionId.Value,
                ContentType = domainEvent.TargetType,
                ContentId = contentId,
                ContentTitle = domainEvent.Title,
                Area = domainEvent.Area,
                OwnerUserId = domainEvent.OwnerId.Value,
                Outcome = domainEvent.Outcome.ToString(),
                ReasonCode = domainEvent.ReasonCode.ToString(),
                ReasonLabel = Diaspora.Contracts.Moderation.V1.ModerationReasons.Label(domainEvent.ReasonCode),
                Note = domainEvent.Note,
                DecidedByUserId = domainEvent.DecidedBy?.Value,
                ConfirmedByUserId = domainEvent.ConfirmedBy?.Value,
                AppealDeadline = domainEvent.AppealDeadline,
                ReporterUserIds = domainEvent.ReporterIds,
                ModuleReportIds = domainEvent.ModuleReportIds,
                TakenAt = domainEvent.At
            },
            cancellationToken);
    }
}

/// <summary>
/// Moves a member onto the reviewer's rung when their request is picked up.
/// <para>
/// <b>The middle of three links, and the one nothing was publishing.</b> Identity's ladder is
/// <c>LimitedAccess -> VerificationPending -> VerificationUnderReview -> Verified</c> and every
/// rung is guarded: <c>Granted</c> targets <c>Verified</c>, which is reachable only from
/// <c>VerificationUnderReview</c>. Submission now puts the member on the first rung and approval
/// takes them off the third, but nothing put them on the second — so an approval would have been
/// refused by the transition table even once everything else worked.
/// </para>
/// <para>
/// Assignment raises no event of its own; it moves the request from <c>Pending</c> to
/// <c>UnderReview</c> through the ordinary status transition, which is what this reads. Any other
/// status move is somebody else's business and is ignored.
/// </para>
/// </summary>
public sealed class VerificationStatusChangedEventHandler
    : DomainEventHandler<VerificationStatusChangedDomainEvent>
{
    private readonly ITrustDecisionPublisher _decisions;

    public VerificationStatusChangedEventHandler(ITrustDecisionPublisher decisions) =>
        _decisions = decisions;

    protected override async Task HandleAsync(
        VerificationStatusChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        if (domainEvent.From != VerificationStatus.Pending
            || domainEvent.To != VerificationStatus.UnderReview)
        {
            return;
        }

        // The same types that move the account on the way in. A professional credential
        // reaching a reviewer's desk should not move somebody's whole account.
        if (!domainEvent.Type.VerifiesTheMember())
        {
            return;
        }

        await _decisions.PublishAsync(
            domainEvent.UserId,
            TrustDecisionOutcome.UnderReview,
            $"{domainEvent.Type} verification picked up for review.",
            "trust-engine",
            cancellationToken);
    }
}

/// <summary>
/// Publishes a change of a member's risk level (RWD-14, CS-4b): the level, never the score or the
/// factors, which stay staff-only. The Financial Platform holds the member's points on High.
/// </summary>
public sealed class MemberRiskLevelChangedEventHandler : DomainEventHandler<MemberRiskLevelChangedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public MemberRiskLevelChangedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override async Task HandleAsync(
        MemberRiskLevelChangedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        await _events.PublishAsync(
            new MemberRiskLevelChangedIntegrationEvent
            {
                UserId = domainEvent.UserId.Value,
                PreviousLevel = domainEvent.From.ToString(),
                CurrentLevel = domainEvent.To.ToString(),
                ChangedAt = domainEvent.At
            },
            cancellationToken);
    }
}

/// <summary>Tells the platform a reviewer asked for more, so the member hears what (7 Nov 2026).</summary>
public sealed class VerificationMoreInformationRequestedEventHandler
    : DomainEventHandler<VerificationMoreInformationRequestedDomainEvent>
{
    private readonly IIntegrationEventPublisher _events;

    public VerificationMoreInformationRequestedEventHandler(IIntegrationEventPublisher events)
    {
        _events = events;
    }

    protected override Task HandleAsync(
        VerificationMoreInformationRequestedDomainEvent domainEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        return _events.PublishAsync(
            new VerificationMoreInformationRequestedIntegrationEvent
            {
                VerificationId = domainEvent.RequestId.Value,
                UserId = domainEvent.UserId.Value,
                VerificationType = domainEvent.Type.ToString(),
                Details = domainEvent.Details,
                RequestedAt = domainEvent.At
            },
            cancellationToken);
    }
}
