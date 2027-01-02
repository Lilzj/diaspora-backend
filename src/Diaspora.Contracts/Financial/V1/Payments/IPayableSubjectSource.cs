using Diaspora.SharedKernel.Results;

namespace Diaspora.Contracts.Financial.V1.Payments;

/// <summary>
/// One kind of thing that a member pays another member for, answered for by the module that owns it (1 Jan 2027).
/// <para>
/// <b>Why a seam.</b> Whoever moves the money knows a type and an identifier, and may not look at what they name. What
/// the thing costs, whose it is and whether it can still be had is known where it lives. So nobody who pays says what
/// they pay, or to whom.
/// </para>
/// </summary>
public interface IPayableSubjectSource
{
    /// <summary>Which kind: one of <see cref="PayableSubjectTypes"/>.</summary>
    string SubjectType { get; }

    /// <summary>
    /// One thing as whoever is signed in sees it now, or null when there is no such thing for them.
    /// </summary>
    Task<PayableSubject?> DescribeAsync(Guid subjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Hands over what was paid for, in the transaction that moves the money.
    /// <para>
    /// A failure means that nothing was changed, and then nothing is paid. When something was changed and the rest
    /// cannot be done, this throws, which takes back both.
    /// </para>
    /// </summary>
    Task<Result> SettleAsync(SubjectPayment payment, CancellationToken cancellationToken = default);
}

/// <summary>Something that can be paid for.</summary>
/// <param name="PayeeUserId">The member who offers it. They get the money, unless an organization does.</param>
/// <param name="Description">What is paid for, as it reads on a statement: "Road bike".</param>
/// <param name="Price">What one payment for it is, or null when there is nothing to pay here.</param>
/// <param name="Standing">Whether it can be had.</param>
public sealed record PayableSubject(
    Guid PayeeUserId, string Description, PayablePrice? Price, PayableStanding Standing)
{
    /// <summary>The organization that gets the money, for something that is offered in its name. Null for a member's own.</summary>
    public Guid? PayeeOrganizationId { get; init; }

    /// <summary>
    /// How many payments for it may stand at a time, for something that does not count by itself what was paid for. Null
    /// when it does. A payment that has gone back in full does not stand any more.
    /// </summary>
    public int? Places { get; init; }

    /// <summary>Whether one member pays for it once. A second payment for something like this is a mistake.</summary>
    public bool OncePerPayer { get; init; }

    /// <summary>
    /// When what is on offer now began. Payments from before were for an earlier offer. Null when there is only one.
    /// </summary>
    public DateTimeOffset? OfferedSince { get; init; }
}

/// <summary>A price in whole units of its currency, such as 12.50.</summary>
public sealed record PayablePrice(decimal Amount, string Currency);

/// <summary>Whether something can be had.</summary>
public enum PayableStanding
{
    /// <summary>It can.</summary>
    Open = 1,

    /// <summary>Not for now.</summary>
    NotNow = 2,

    /// <summary>It is over: sold, let, held or taken away.</summary>
    Over = 3,

    /// <summary>It can, by whoever has a place. The one who asks has none yet.</summary>
    PlaceFirst = 4
}

/// <summary>A payment that is being made for something.</summary>
public sealed record SubjectPayment(
    Guid SubjectId, Guid PaymentId, Guid PayerUserId, PayablePrice Price, DateTimeOffset PaidAt);

/// <summary>The kinds of things that members pay each other for, by the names that payments give them.</summary>
public static class PayableSubjectTypes
{
    public const string MarketplaceListing = "MarketplaceListing";
    public const string HousingListing = "HousingListing";
    public const string Event = "Event";
}
