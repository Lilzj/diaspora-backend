using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Trust.Domain.Events;

/// <summary>
/// What the domain events of the verification aggregate say about their check.
/// <para>
/// These are in-process facts, dispatched by the platform's
/// <c>IDomainEventDispatcher</c> after the aggregate is saved. They are deliberately
/// separate from the module's <em>integration</em> events: a domain event carries the
/// module's own types and may change freely, while an integration event is a published
/// contract other services parse. Handlers translate one into the other at the boundary,
/// which is what lets the outbound contract stay frozen while the domain keeps moving.
/// </para>
/// </summary>
public interface IVerificationNews
{
    VerificationRequestId RequestId { get; }

    UserId UserId { get; }

    VerificationType Type { get; }

    /// <summary>The country it is about, for a check that names one.</summary>
    string? TargetCountry { get; }

    DateTimeOffset At { get; }
}

/// <summary>Raised when a check is sent, and again when the person answers its reviewer.</summary>
/// <param name="IsAnswer">
/// Whether the check was already there, and this is the person answering its reviewer (23 Dec 2026). Their account
/// moved when they first asked, and may have moved on since.
/// </param>
public sealed record VerificationSubmittedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? Nationality,
    string? ResidenceCountry,
    string? TargetCountry,
    DateTimeOffset At,
    bool IsAnswer = false) : DomainEvent, IVerificationNews;

/// <summary>Raised on every legal status move, including ones with a richer event beside them.</summary>
public sealed record VerificationStatusChangedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    VerificationStatus From,
    VerificationStatus To,
    DateTimeOffset At) : DomainEvent;

/// <summary>Raised when the whole of a claim is approved, by a reviewer, a rule or an appeal.</summary>
public sealed record VerificationApprovedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? TargetCountry,
    Guid? SubjectId,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset At) : DomainEvent, IVerificationNews;

/// <summary>
/// Raised when a reviewer approves part of a claim, which gives the member nothing until the rest is approved.
/// Its own event, so that nothing listening for an approval can take it for one.
/// </summary>
public sealed record VerificationPartiallyApprovedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? TargetCountry,
    Guid? SubjectId,
    string Details,
    DateTimeOffset At) : DomainEvent, IVerificationNews;

/// <summary>
/// Raised when a verification is refused, by a reviewer or by a rule.
/// <para>
/// <b>B3.0.1</b> added <paramref name="TargetCountry"/>. The aggregate has always known which
/// community a country claim was about; the refusal event simply never carried it forward, so
/// a consumer holding a per-country projection had nothing to attribute the refusal to.
/// </para>
/// </summary>
public sealed record VerificationRejectedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? TargetCountry,
    Guid? SubjectId,
    VerificationRejectionReason Reason,
    string? Details,
    DateTimeOffset At) : DomainEvent, IVerificationNews;

public sealed record VerificationMoreInformationRequestedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string Details,
    DateTimeOffset At) : DomainEvent;

/// <summary>
/// Raised when a granted verification lapses on its own expiry.
/// <para><b>B3.0.1</b> added <paramref name="TargetCountry"/>.</para>
/// </summary>
public sealed record VerificationExpiredDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? TargetCountry,
    Guid? SubjectId,
    DateTimeOffset At) : DomainEvent, IVerificationNews;

/// <summary>
/// Raised when an approved verification is withdrawn for cause.
/// <para><b>B3.0.1</b> added <paramref name="TargetCountry"/>.</para>
/// </summary>
/// <param name="Partial">Only part of it was approved, so the member held nothing that can be taken.</param>
public sealed record VerificationRevokedDomainEvent(
    VerificationRequestId RequestId,
    UserId UserId,
    VerificationType Type,
    string? TargetCountry,
    Guid? SubjectId,
    bool Partial,
    string Reason,
    DateTimeOffset At) : DomainEvent, IVerificationNews;
