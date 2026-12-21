namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// How long the data an erasure keeps is kept, and the words the member's receipt uses to say so
/// (owner's decisions 5 and 6, 21 Dec 2026).
/// <para>
/// <b>One place produces both reasons.</b> Money records are kept for the statutory period and safety
/// records for twelve months, and a receipt that said "7 years" in one module and "seven years" in
/// another — or kept saying seven after the accountant said ten — would be the receipt contradicting
/// itself. The periods are recovery policies, <c>financial.ledger</c> and <c>trust.complaints</c>, where
/// the privacy audit and the retention worker read them; a module asks this rather than the policy
/// catalogue, which business modules do not see.
/// </para>
/// </summary>
public interface IErasureRetention
{
    /// <summary>
    /// How long financial records are kept after an erasure: the <c>financial.ledger</c> recovery
    /// policy's retention period, or seven years when no policy declares one.
    /// </summary>
    TimeSpan FinancialRecords { get; }

    /// <summary>
    /// How long the records a complaint or legal claim may need are kept — strikes, bans, appeals and
    /// the moderation cases about the member: the <c>trust.complaints</c> recovery policy's retention
    /// period, or 365 days when no policy declares one.
    /// </summary>
    TimeSpan Complaints { get; }

    /// <summary>
    /// The receipt's reason for a financial record that is kept: "Financial records are kept for
    /// {N} years, as the law requires, then deleted. They are keyed to an identifier that no longer
    /// names you."
    /// </summary>
    string FinancialRecordsReason { get; }

    /// <summary>
    /// The receipt's reason for a safety record that is kept: "Kept for {N} months for complaints and
    /// legal claims, then deleted."
    /// </summary>
    string ComplaintsReason { get; }
}
