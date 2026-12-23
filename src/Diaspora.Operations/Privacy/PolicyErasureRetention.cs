using System.Globalization;
using Diaspora.Platform.Operations.Policies;
using Diaspora.Platform.Operations.Privacy;

namespace Diaspora.Operations.Privacy;

/// <summary>
/// <see cref="IErasureRetention"/> from the operational policy catalogue (21 Dec 2026).
/// <para>
/// <b>The periods are the recovery policies' own,</b> read the way <see cref="PrivacyAuditor"/> reads them,
/// so the receipt, the privacy audit and the retention worker cannot disagree about how long anything is
/// kept. <c>financial.ledger</c> declares seven years; a deployment that must keep ten declares it again at
/// a higher version, and every receipt says ten from then on. The fallbacks — seven years, 365 days — are
/// the owner's decisions, for a host that declares neither policy.
/// </para>
/// <para>
/// <b>The words are said once, here.</b> Whole years for money, because a statutory period is set in
/// years; whole months for complaints, because "12 months" is how the owner put it and how a member reads
/// it. A period that is not a whole number of either is rounded to the nearest, and never to zero.
/// </para>
/// <para>
/// A singleton: the catalogue is composed once and frozen, so the answer cannot change under a running
/// host.
/// </para>
/// </summary>
public sealed class PolicyErasureRetention : IErasureRetention
{
    /// <summary>The statutory period until the accountant says otherwise (owner's decision 5).</summary>
    public static readonly TimeSpan FinancialRecordsFallback = TimeSpan.FromDays(365 * 7);

    /// <summary>The safety period the owner set (owner's decision 6).</summary>
    public static readonly TimeSpan ComplaintsFallback = TimeSpan.FromDays(365);

    public PolicyErasureRetention(IOperationalPolicyCatalog policies)
    {
        ArgumentNullException.ThrowIfNull(policies);

        FinancialRecords = RetentionOf(policies, OperationalPolicyNames.Recovery.FinancialLedger)
            ?? FinancialRecordsFallback;

        Complaints = RetentionOf(policies, OperationalPolicyNames.Recovery.TrustComplaints)
            ?? ComplaintsFallback;

        FinancialRecordsReason =
            $"Financial records are kept for {Count(Years(FinancialRecords), "year")}, as the law requires, "
            + "then deleted. They show you as a deleted member.";

        ComplaintsReason =
            $"Kept for {Count(Months(Complaints), "month")} for complaints and legal claims, then deleted.";

        SecurityActivityReason =
            $"Kept for {Count(Months(Complaints), "month")} in case your account was misused, then deleted. "
            + "It includes the devices and internet addresses you signed in from.";
    }

    public TimeSpan FinancialRecords { get; }

    public TimeSpan Complaints { get; }

    public string FinancialRecordsReason { get; }

    public string ComplaintsReason { get; }

    public string SecurityActivityReason { get; }

    public string BannedContactsReason(string because)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(because);

        return $"Kept for {Count(Months(Complaints), "month")}, because {because}, then deleted.";
    }

    private static TimeSpan? RetentionOf(IOperationalPolicyCatalog policies, string name) =>
        policies.Find<RecoveryPolicy>(name)?.RetentionPeriod;

    private static int Years(TimeSpan period) =>
        Math.Max(1, (int)Math.Round(period.TotalDays / 365, MidpointRounding.AwayFromZero));

    private static int Months(TimeSpan period) =>
        Math.Max(1, (int)Math.Round(period.TotalDays * 12 / 365, MidpointRounding.AwayFromZero));

    private static string Count(int value, string unit) =>
        value == 1
            ? $"1 {unit}"
            : $"{value.ToString(CultureInfo.InvariantCulture)} {unit}s";
}
