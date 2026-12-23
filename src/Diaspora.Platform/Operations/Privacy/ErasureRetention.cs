namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// How long the data an erasure keeps is kept, and the words the member's receipt uses to say so
/// (owner's decisions 5 and 6, 21 Dec 2026).
/// <para>
/// <b>One place produces every reason with a period in it.</b> Money records are kept for the statutory period
/// and safety records for twelve months, and a receipt that said "7 years" in one module and "seven years" in
/// another — or kept saying seven after the accountant said ten — would be the receipt contradicting
/// itself. The periods are recovery policies, <c>financial.ledger</c> and <c>trust.complaints</c>, where
/// the privacy audit and the retention worker read them; a module asks this rather than the policy
/// catalogue, which has the period and not the words.
/// </para>
/// <para>
/// <b>A module does not write these words into a line itself (23 Dec 2026).</b> <see cref="KeptUntil"/> does, and marks
/// the line with what ends it, which is what makes the "then deleted" true.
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
    /// How long the records a complaint or legal claim may need are kept — strikes, bans, appeals,
    /// the moderation cases about the member, and the account's security activity: the
    /// <c>trust.complaints</c> recovery policy's retention period, or 365 days when no policy declares one.
    /// </summary>
    TimeSpan Complaints { get; }

    /// <summary>
    /// The receipt's reason for a financial record that is kept: "Financial records are kept for
    /// {N} years, as the law requires, then deleted. They show you as a deleted member."
    /// </summary>
    string FinancialRecordsReason { get; }

    /// <summary>
    /// The receipt's reason for a safety record that is kept: "Kept for {N} months for complaints and
    /// legal claims, then deleted."
    /// </summary>
    string ComplaintsReason { get; }

    /// <summary>
    /// The receipt's reason for the record of sign-ins, lockouts and changes to the account: "Kept for
    /// {N} months in case your account was misused, then deleted. It includes the devices and internet
    /// addresses you signed in from."
    /// <para>
    /// <b>It says what is in it.</b> Every other record that stays shows a deleted member. This one also
    /// says where somebody was and what they held in their hand, and a reason that left that out would be
    /// the receipt keeping something back.
    /// </para>
    /// </summary>
    string SecurityActivityReason { get; }

    /// <summary>
    /// The receipt's reason for the address and number of somebody who may not come back yet, kept as a code: "Kept for
    /// {N} months, because {why}, then deleted."
    /// </summary>
    /// <param name="because">What staff did, as the member knows it: "your account is suspended".</param>
    string BannedContactsReason(string because);
}
