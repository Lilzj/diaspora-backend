namespace Diaspora.Modules.Financial.Extensibility.Memberships;

/// <summary>
/// The little B15 is allowed to know about a community membership it is taking money for.
/// <para>
/// <b>Who holds the membership, which body runs it, whether it is waiting to be paid for, and what is
/// due.</b> B15 needs the first to refuse a caller paying for somebody else's membership, the second for
/// the audit trail, the third so a payment is not taken for a membership that was never approved, and the
/// last because the amount on a payment comes from whoever makes it (31 Dec 2026).
/// </para>
/// <para>
/// <b>Why a seam and not a module reference.</b> B15 references no vertical, which is what lets it
/// be the sole owner of money without becoming a dependency of every module that sells something.
/// The membership is B18's aggregate; B18 composes after B15 and registers the implementation, and
/// the direction of the arrow never reverses.
/// </para>
/// <para>
/// <b>The default is refusal.</b> With no implementation registered, <see cref="DescribeAsync"/>
/// returns null and the binding is refused as "no such membership" — not allowed through on the
/// grounds that nothing objected. A capability model whose failure mode is "grant" is not a
/// capability model, and this one moves money.
/// </para>
/// </summary>
public interface IMembershipSubjectAuthority
{
    /// <summary>
    /// Describes the membership, or returns null when it does not exist or cannot be seen.
    /// </summary>
    Task<MembershipSubjectFacts?> DescribeAsync(
        Guid membershipId, CancellationToken cancellationToken = default);
}

/// <summary>
/// What the owning module says about one membership.
/// <para>
/// Deliberately not the membership: no tier, no history, no name. Each of those would be a field B15 could
/// start deciding with, and B15 decides nothing about a membership. What is due is an answer like the
/// others: which tier it comes from, and whether a payment can be made at all, stays with the owner.
/// </para>
/// </summary>
public sealed record MembershipSubjectFacts
{
    /// <summary>The member who holds it. The caller must be this person.</summary>
    public required Guid MemberUserId { get; init; }

    /// <summary>B12's organization, for the audit trail.</summary>
    public required Guid OrganizationId { get; init; }

    /// <summary>
    /// Whether the membership is in a state that is waiting for a payment.
    /// <para>
    /// <b>The owning module's judgement, and B15 does not second-guess it.</b> Approved,
    /// payment-failed and renewal-due are all waiting; active, rejected and cancelled are not.
    /// Encoding that ladder here would be a second copy of somebody else's state machine.
    /// </para>
    /// </summary>
    public required bool IsAwaitingPayment { get; init; }

    /// <summary>
    /// What the next payment has to be, to the penny. Null when none can be made now: the membership is
    /// free, or its organization takes no money.
    /// <para>
    /// Apart from <see cref="IsAwaitingPayment"/>, because a membership that was paid for still has to be
    /// activated when its organization stops taking money a moment later.
    /// </para>
    /// </summary>
    public required MembershipAmountDue? Due { get; init; }

    /// <summary>
    /// When the membership last became active, or null when it never was. A payment recorded before then
    /// has bought what it was for.
    /// </summary>
    public required DateTimeOffset? LastActivatedAt { get; init; }
}

/// <summary>An amount as the module that owns the membership keeps it, in the currency's smallest unit.</summary>
public sealed record MembershipAmountDue(long MinorUnits, string Currency, int Exponent);
