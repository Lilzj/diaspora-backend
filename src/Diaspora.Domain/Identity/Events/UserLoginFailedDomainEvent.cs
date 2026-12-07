using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Events;

/// <summary>
/// Raised on a wrong password against a known account.
/// <para>
/// <paramref name="LockedOut"/> is true when this wrong password started a temporary lockout, and
/// <paramref name="LockoutEndsAt"/> then says when signing in opens again. Nothing is raised for a
/// password tried during a lockout, so a lockout is announced once.
/// </para>
/// </summary>
public sealed record UserLoginFailedDomainEvent(
    UserId UserId,
    int FailedAttempts,
    bool LockedOut,
    DateTimeOffset AttemptedAt,
    DateTimeOffset? LockoutEndsAt = null) : DomainEvent;
