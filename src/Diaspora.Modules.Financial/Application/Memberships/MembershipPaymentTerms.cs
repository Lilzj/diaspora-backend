using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.ValueObjects;
using Diaspora.Modules.Financial.Extensibility.Memberships;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Memberships;

/// <summary>
/// Whether a payment is the one a membership waits for (31 Dec 2026).
/// <para>
/// <b>Asked at every step that brings the money closer</b>: when a payment is started, before a provider is asked for
/// the money, before it is taken, and when it is attached to the membership. A price can change between any two of
/// them, and so can the membership. One answer for all four, so that no two of them disagree.
/// </para>
/// </summary>
public sealed class MembershipPaymentTerms
{
    private readonly IMembershipSubjectAuthority _memberships;

    public MembershipPaymentTerms(IMembershipSubjectAuthority memberships) => _memberships = memberships;

    /// <summary>Success for a payment that is for something else.</summary>
    public async Task<Result> CheckAsync(
        SubjectReference? subject, Guid payerUserId, Money amount, CancellationToken cancellationToken) =>
        IsForMembership(subject)
            ? Check(await _memberships.DescribeAsync(subject!.SubjectId, cancellationToken), payerUserId, amount)
            : Result.Success();

    public static bool IsForMembership(SubjectReference? subject) =>
        subject?.SubjectType == MonetizationSubjectType.CommunityMembership;

    public static Result Check(MembershipSubjectFacts? facts, Guid payerUserId, Money amount)
    {
        ArgumentNullException.ThrowIfNull(amount);

        // One answer for both, so that nobody learns from it which memberships there are. Nothing is there either when
        // no module is registered to answer, and then nobody can vouch for a payment.
        if (facts is null || facts.MemberUserId != payerUserId)
        {
            return Result.Failure(Error.NotFound(
                FinancialErrorCodes.MembershipNotFound, "No membership of yours with that identifier."));
        }

        if (!facts.IsAwaitingPayment)
        {
            return Result.Failure(Error.Conflict(
                FinancialErrorCodes.MembershipPaymentAlreadyBound, "That membership is not waiting for a payment."));
        }

        if (facts.Due is not { } due)
        {
            return Result.Failure(Error.Conflict(
                FinancialErrorCodes.MembershipNotPayable, "This membership takes no payment at the moment."));
        }

        var price = Money.FromMinorUnits(due.MinorUnits, due.Currency, due.Exponent);

        return amount.SharesCurrencyWith(price) && amount.MinorUnits == price.MinorUnits
            ? Result.Success()
            : Result.Failure(Error.Conflict(
                FinancialErrorCodes.MembershipAmountMismatch, $"This membership costs {price}."));
    }
}
