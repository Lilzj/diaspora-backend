namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// The receipt's lines for what an erasure keeps for a while and then deletes (23 Dec 2026).
/// <para>
/// <b>The only place such a line is built</b>, so the words a member reads and the end the platform acts on cannot come
/// apart. Before this, each module wrote the sentence into an ordinary line. Nothing could tell which lines promised
/// something, so nothing was there to keep the promise. A test refuses the words anywhere else.
/// </para>
/// <para>
/// Nothing held is said as nothing held, as in every other line, and then has no end either.
/// </para>
/// </summary>
public static class KeptUntil
{
    /// <summary>
    /// Kept while somebody still has to look at it. The words are the module's own, because each keeps something else
    /// meanwhile: a listing is closed to buyers, a frozen wallet is left as it is.
    /// </summary>
    public static ErasureResult ReviewEnds(string module, string dataSet, int count, string reason) =>
        Line(module, dataSet, count, reason, ErasureRetentionEnd.ReviewEnds);

    /// <summary>Kept because a complaint or a legal claim may need it.</summary>
    /// <param name="first">What to say before why it is kept, for a record of which only a part stays.</param>
    public static ErasureResult ComplaintsPeriodEnds(
        IErasureRetention retention, string module, string dataSet, int count, string? first = null)
    {
        ArgumentNullException.ThrowIfNull(retention);

        return Line(
            module,
            dataSet,
            count,
            Sentence(first, retention.ComplaintsReason),
            ErasureRetentionEnd.ComplaintsPeriodEnds);
    }

    /// <summary>
    /// The same, said to every member alike whether there is anything or not, and never how much. A line that appeared
    /// for some members only would tell them what the platform does not tell anybody: that they were reported.
    /// </summary>
    public static ErasureResult ComplaintsPeriodEndsForEverybody(
        IErasureRetention retention, string module, string dataSet, string first)
    {
        ArgumentNullException.ThrowIfNull(retention);

        return new ErasureResult(
            module, dataSet, ErasureOutcome.Retained, RecordsAffected: 0, Sentence(first, retention.ComplaintsReason))
        {
            Until = ErasureRetentionEnd.ComplaintsPeriodEnds
        };
    }

    /// <summary>
    /// The line for what was reported about somebody's things in one module, and for what moderators wrote about them,
    /// when it goes. While it is kept there is none: the line above speaks for every module, and one of a module's own
    /// would tell a member that there is something. So it is only ever in the receipt of a later run.
    /// </summary>
    /// <param name="removed">How many go now. Null while they are kept.</param>
    public static IEnumerable<ErasureResult> SafetyRecordsThatGo(string module, int? removed) =>
        removed is { } count
            ?
            [
                new ErasureResult(
                    module,
                    "reports about what you published, and moderators' notes",
                    count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted,
                    count)
            ]
            : [];

    /// <summary>
    /// The record of sign-ins and changes to the account. It has the period of a complaint and words of its own, because
    /// it also says where somebody was.
    /// </summary>
    public static ErasureResult SecurityActivityPeriodEnds(
        IErasureRetention retention, string module, string dataSet, int count)
    {
        ArgumentNullException.ThrowIfNull(retention);

        return Line(
            module, dataSet, count, retention.SecurityActivityReason, ErasureRetentionEnd.ComplaintsPeriodEnds);
    }

    /// <summary>
    /// The address and number of somebody who may not come back yet, as a code. Each has the day it ends written beside
    /// it, so it does not wait for anything else. The line also says what it is there for: somebody who does not know
    /// it would only find out when they are refused.
    /// </summary>
    public static ErasureResult BanEnds(string module, string dataSet, int count, string reason) =>
        Line(
            module,
            dataSet,
            count,
            Sentence(reason, "Until then, no new account can be opened with the same details."),
            ErasureRetentionEnd.BanEnds);

    /// <summary>The record of money, which the law says to keep.</summary>
    /// <param name="first">What becomes of something still running, said before why its record is kept.</param>
    /// <param name="last">Anything else that is true of this record only.</param>
    public static ErasureResult FinancialPeriodEnds(
        IErasureRetention retention,
        string module,
        string dataSet,
        int count,
        string? first = null,
        string? last = null)
    {
        ArgumentNullException.ThrowIfNull(retention);

        var reason = Sentence(first, retention.FinancialRecordsReason);

        return Line(
            module,
            dataSet,
            count,
            last is null ? reason : Sentence(reason, last),
            ErasureRetentionEnd.FinancialPeriodEnds);
    }

    private static ErasureResult Line(
        string module, string dataSet, int count, string reason, ErasureRetentionEnd until)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        return count == 0
            ? new ErasureResult(module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new ErasureResult(module, dataSet, ErasureOutcome.Retained, count, reason) { Until = until };
    }

    private static string Sentence(string? first, string then) =>
        string.IsNullOrWhiteSpace(first) ? then : $"{first} {then}";
}
