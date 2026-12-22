using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Enums;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Events;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Policies;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Domain.Memberships;

/// <summary>
/// An owner asking a member to take an organization over (owner's decision, 22 Dec 2026).
/// <para>
/// <b>Nobody is given an organization without being asked.</b> Its only owner cannot leave it, and cannot
/// delete their account while other people belong to it. Until the member says yes, nothing changes.
/// </para>
/// <para>
/// <b>One that ran out is closed from that moment</b>, not from when something gets round to marking it,
/// so ask <see cref="StatusAt"/> and not <see cref="Status"/>.
/// </para>
/// </summary>
public sealed class OrganizationOwnershipOffer
    : AggregateRoot<OrganizationOwnershipOfferId>, IAuditableEntity
{
    private OrganizationOwnershipOffer(
        OrganizationOwnershipOfferId id,
        OrganizationId organizationId,
        UserId offeredBy,
        UserId offeredTo,
        string? message,
        DateTimeOffset offeredAt,
        DateTimeOffset expiresAt) : base(id)
    {
        OrganizationId = organizationId;
        OfferedBy = offeredBy;
        OfferedTo = offeredTo;
        Message = message;
        OfferedAt = offeredAt;
        ExpiresAt = expiresAt;
        Status = OwnershipOfferStatus.Offered;
    }

    private OrganizationOwnershipOffer() { }

    public OrganizationId OrganizationId { get; private set; } = default!;

    /// <summary>The owner who asked.</summary>
    public UserId OfferedBy { get; private set; } = default!;

    /// <summary>The member who was asked, and the only person who can answer.</summary>
    public UserId OfferedTo { get; private set; } = default!;

    /// <summary>What the owner wrote to them, if anything.</summary>
    public string? Message { get; private set; }

    public DateTimeOffset OfferedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>
    /// What was last written down. One that ran out says <c>Offered</c> here until another is made.
    /// </summary>
    public OwnershipOfferStatus Status { get; private set; }

    /// <summary>When they answered. Null for one that was taken back or ran out.</summary>
    public DateTimeOffset? AnsweredAt { get; private set; }

    /// <summary>Why they said no, if they said. For the organization's owners.</summary>
    public string? DeclineReason { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public string? CreatedBy { get; private set; }

    public DateTimeOffset? ModifiedAt { get; private set; }

    public string? ModifiedBy { get; private set; }

    public OwnershipOfferStatus StatusAt(DateTimeOffset now) =>
        Status == OwnershipOfferStatus.Offered && now >= ExpiresAt ? OwnershipOfferStatus.Expired : Status;

    public bool IsOpenAt(DateTimeOffset now) => StatusAt(now) == OwnershipOfferStatus.Offered;

    /// <summary>
    /// Asks them. The caller has established that <paramref name="offeredBy"/> owns the organization, that
    /// <paramref name="offeredTo"/> belongs to it, and that nobody else is being asked.
    /// </summary>
    public static OrganizationOwnershipOffer Make(
        OrganizationOwnershipOfferId id,
        OrganizationId organizationId,
        UserId offeredBy,
        UserId offeredTo,
        string? message,
        DateTimeOffset now,
        DateTimeOffset expiresAt)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(organizationId);
        ArgumentNullException.ThrowIfNull(offeredBy);
        ArgumentNullException.ThrowIfNull(offeredTo);

        var offer = new OrganizationOwnershipOffer(
            id, organizationId, offeredBy, offeredTo, Clip(message), now, expiresAt);

        offer.RaiseDomainEvent(new OrganizationOwnershipOfferedDomainEvent
        {
            OrganizationId = organizationId,
            OfferedTo = offeredTo,
            OfferedAt = now,
            ExpiresAt = expiresAt
        });

        return offer;
    }

    /// <summary>They say yes. Whoever calls this moves the two roles in the same save.</summary>
    public Result Accept(DateTimeOffset now) => Answer(OwnershipOfferStatus.Accepted, now, reason: null);

    /// <summary>They say no, with a reason if they like.</summary>
    public Result Decline(DateTimeOffset now, string? reason) =>
        Answer(OwnershipOfferStatus.Declined, now, reason);

    /// <summary>
    /// Ends one that nobody has answered: it ran out, or an owner took it back. Nobody is told, because
    /// nothing came of it.
    /// </summary>
    public Result Close(DateTimeOffset now)
    {
        if (Status != OwnershipOfferStatus.Offered)
        {
            return Result.Failure(CommunityLifeErrors.OwnershipOfferNotOpen);
        }

        Status = IsOpenAt(now) ? OwnershipOfferStatus.Withdrawn : OwnershipOfferStatus.Expired;

        return Result.Success();
    }

    public void SetCreated(DateTimeOffset timestamp, string? userId)
    {
        CreatedAt = timestamp;
        CreatedBy = userId;
    }

    public void SetModified(DateTimeOffset timestamp, string? userId)
    {
        ModifiedAt = timestamp;
        ModifiedBy = userId;
    }

    private Result Answer(OwnershipOfferStatus answer, DateTimeOffset now, string? reason)
    {
        if (!IsOpenAt(now))
        {
            return Result.Failure(CommunityLifeErrors.OwnershipOfferNotOpen);
        }

        Status = answer;
        AnsweredAt = now;
        DeclineReason = Clip(reason);

        RaiseDomainEvent(new OrganizationOwnershipAnsweredDomainEvent
        {
            OrganizationId = OrganizationId,
            OfferedBy = OfferedBy,
            Accepted = answer == OwnershipOfferStatus.Accepted,
            AnsweredAt = now
        });

        return Result.Success();
    }

    private static string? Clip(string? value)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > CommunityLifeLimits.MaxNoteLength
            ? trimmed[..CommunityLifeLimits.MaxNoteLength]
            : trimmed;
    }
}
