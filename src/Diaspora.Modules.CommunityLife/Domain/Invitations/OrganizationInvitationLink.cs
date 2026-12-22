using Diaspora.Domain.Abstractions;
using Diaspora.Modules.CommunityLife.Domain.Errors;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityLife.Domain.Invitations;

/// <summary>
/// A private link that invites one person into an organization. The owner's decision, 22 Dec 2026.
/// <para>
/// <b>An administrator sends it themselves, and Diaspora writes to nobody.</b> So nobody has to be looked up
/// to be invited, the administrator learns nothing about who is on Diaspora, and the link reaches somebody
/// who is not on it yet.
/// </para>
/// <para>
/// <b>Whoever opens it first can use it, so it carries no role</b>: it only ever makes ordinary members. It
/// works once, ends after a week and can be cancelled before it is opened.
/// </para>
/// <para>
/// <b>Opening it is not joining.</b> It turns into an ordinary invitation, a pending
/// <see cref="Memberships.OrganizationMembership"/>, which that person then accepts or declines.
/// </para>
/// <para>
/// Not soft-deletable, and not kept either: the membership sweep deletes one a month after it ended.
/// </para>
/// </summary>
public sealed class OrganizationInvitationLink
    : AggregateRoot<OrganizationInvitationLinkId>, IAuditableEntity
{
    /// <summary>How long an administrator's own words about a link may be.</summary>
    public const int MaxLabelLength = 100;

    private OrganizationInvitationLink(
        OrganizationInvitationLinkId id,
        OrganizationId organizationId,
        string codeHash,
        UserId createdByUserId,
        string? label,
        DateTimeOffset createdAt,
        DateTimeOffset expiresAt) : base(id)
    {
        OrganizationId = organizationId;
        CodeHash = codeHash;
        CreatedByUserId = createdByUserId;
        Label = label;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    private OrganizationInvitationLink() { }

    public OrganizationId OrganizationId { get; private set; } = default!;

    /// <summary>The hash of its <see cref="InvitationCode"/>. The code itself is not here to be read.</summary>
    public string CodeHash { get; private set; } = string.Empty;

    /// <summary>
    /// The administrator who made it, and who the person it lets in was invited by. Once they no longer run
    /// the organization it opens nothing.
    /// </summary>
    public UserId CreatedByUserId { get; private set; } = default!;

    /// <summary>
    /// What tells one link from another on the administrators' list, usually who it is for. Theirs alone:
    /// whoever opens the link is never shown it.
    /// </summary>
    public string? Label { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public DateTimeOffset? UsedAt { get; private set; }

    public UserId? UsedByUserId { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    /// <summary>
    /// Bumped on every change. The optimistic-concurrency token, and what makes the link work once when two
    /// people open it together: the second to save finds it changed.
    /// </summary>
    public int Revision { get; private set; }

    // ── Auditing ────────────────────────────────────────────────────────────────────────────

    public DateTimeOffset CreatedAt { get; private set; }

    public string? CreatedBy { get; private set; }

    public DateTimeOffset? ModifiedAt { get; private set; }

    public string? ModifiedBy { get; private set; }

    public static OrganizationInvitationLink Create(
        OrganizationInvitationLinkId id,
        OrganizationId organizationId,
        InvitationCode code,
        UserId createdByUserId,
        string? label,
        DateTimeOffset now,
        TimeSpan lifetime)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(organizationId);
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(createdByUserId);

        var trimmed = label?.Trim();

        return new OrganizationInvitationLink(
            id,
            organizationId,
            code.Hash,
            createdByUserId,
            string.IsNullOrEmpty(trimmed) ? null : trimmed[..Math.Min(trimmed.Length, MaxLabelLength)],
            now,
            now + lifetime);
    }

    /// <summary>Whether somebody can still open it, and what to tell them when nobody can.</summary>
    public Result CanBeOpened(DateTimeOffset now)
    {
        if (UsedAt is not null)
        {
            return Result.Failure(CommunityLifeErrors.InvitationUsed);
        }

        if (CancelledAt is not null)
        {
            return Result.Failure(CommunityLifeErrors.InvitationCancelled);
        }

        return now < ExpiresAt
            ? Result.Success()
            : Result.Failure(CommunityLifeErrors.InvitationExpired);
    }

    /// <summary>Somebody opened it, and nobody else can.</summary>
    public Result Use(UserId usedBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(usedBy);

        var open = CanBeOpened(now);

        if (open.IsFailure)
        {
            return open;
        }

        UsedAt = now;
        UsedByUserId = usedBy;
        ModifiedAt = now;
        Revision++;

        return Result.Success();
    }

    /// <summary>
    /// An administrator ends it before anybody opens it. One that has ended already stays as it is, because
    /// what they asked for is true.
    /// </summary>
    public Result Cancel(DateTimeOffset now)
    {
        if (UsedAt is not null)
        {
            return Result.Failure(CommunityLifeErrors.InvitationLinkOpened);
        }

        if (CanBeOpened(now).IsFailure)
        {
            return Result.Success();
        }

        CancelledAt = now;
        ModifiedAt = now;
        Revision++;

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
}
