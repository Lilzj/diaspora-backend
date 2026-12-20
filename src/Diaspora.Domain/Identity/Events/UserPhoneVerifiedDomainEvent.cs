using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Domain.Identity.Events;

/// <summary>
/// Raised when a phone code proves a number: at registration, where the member reaches limited
/// access, and since 20 Dec 2026 when a signed-in member moves to a new number.
/// </summary>
public sealed record UserPhoneVerifiedDomainEvent(
    UserId UserId,
    string PhoneNumber,
    DateTimeOffset VerifiedAt) : DomainEvent;
