using System.Globalization;
using Diaspora.Modules.Creator.Domain.Earnings;
using Diaspora.Modules.Creator.Domain.Repositories;
using Diaspora.Modules.Creator.Options;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Text;
using Microsoft.Extensions.Options;

namespace Diaspora.Modules.Creator.Application.Privacy;

/// <summary>
/// The creator earnings a member must wait for before their account can be deleted (22 Dec 2026, PR 5a).
/// <para>
/// <b>Money outstanding refuses a deletion</b> (the owner's second decision), and an earning that has not
/// cleared is money the member is owed. It clears after <see cref="CreatorRevenueShareOptions.ClearingDays"/>,
/// which is as long as the wait before an erasure: one recorded in the middle of that wait would still be
/// pending when the account went, and nothing pays somebody who has gone.
/// </para>
/// <para>
/// <b>Only what is pending.</b> One that has cleared is in their wallet, and the wallet refuses the deletion for
/// itself. The sweep asks again when the wait ends, moves the deletion back a week and says why.
/// </para>
/// </summary>
public sealed class CreatorEarningBlockers : IAccountDeletionBlockerProvider
{
    private readonly ICreatorEarningRepository _earnings;
    private readonly CreatorRevenueShareOptions _shares;

    public CreatorEarningBlockers(
        ICreatorEarningRepository earnings, IOptions<CreatorRevenueShareOptions> shares)
    {
        ArgumentNullException.ThrowIfNull(earnings);
        ArgumentNullException.ThrowIfNull(shares);

        _earnings = earnings;
        _shares = shares.Value;
    }

    public string Module => CreatorModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var pending = await _earnings.ListPendingForUserAsync(userId, cancellationToken);

        // By currency: two of them add up to a number that is not money in either.
        return
        [
            .. pending
                .GroupBy(earning => (earning.Currency, earning.Exponent))
                .OrderBy(group => group.Key.Currency, StringComparer.Ordinal)
                .Select(group => Blocker(group.Key.Currency, group.Key.Exponent, [.. group]))
                .OfType<AccountDeletionBlocker>()
        ];
    }

    private AccountDeletionBlocker? Blocker(string currency, int exponent, List<CreatorEarning> earnings)
    {
        var amount = earnings.Sum(earning => earning.AmountMinorUnits) / (decimal)Math.Pow(10, exponent);

        if (amount <= 0)
        {
            return null;
        }

        var words = $"{amount.ToString($"N{exponent}", CultureInfo.InvariantCulture)} {currency}";
        var by = DateWords.Date(DateOnly.FromDateTime(
            earnings.Max(earning => earning.OccurredAt).AddDays(Math.Max(0, _shares.ClearingDays)).UtcDateTime));

        return new AccountDeletionBlocker(
            Module,
            AccountDeletionBlockerKind.PendingEarnings,
            $"You have {words} of creator earnings that have not reached your wallet yet. "
            + $"They will by {by}. Withdraw them first.",
            SubjectId: null,
            SubjectName: null,
            amount,
            currency);
    }
}
