using Diaspora.SharedKernel;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Primitives;

namespace Diaspora.Modules.Trust.Domain;

/// <summary>
/// One reviewer's recorded decision on a verification request.
/// <para>
/// Append-only. A review is never edited or deleted — if a reviewer changes their mind, a
/// second review is added and the request's status follows the latest. Verification is one
/// of the few places on the platform where "who decided this, when, and on what evidence"
/// has to survive the decision being reversed.
/// </para>
/// <para>
/// <b>An erasure is the one exception (23 Dec 2026)</b>, and it leaves the decision as it was. The note goes with
/// what the member sent, which it may repeat, and the name of a member of staff who has left goes with their
/// account.
/// </para>
/// </summary>
public sealed class VerificationReview : Entity<VerificationReviewId>
{
    public const int MaxNotesLength = 2000;
    public const int MaxReviewerNameLength = 200;

    public VerificationRequestId RequestId { get; private set; } = default!;

    /// <summary>
    /// Who decided. Null when a rule decided — <see cref="DecisionMode"/> says which, and
    /// <see cref="DecidedByName"/> then carries the rule's name.
    /// </summary>
    public UserId? ReviewerId { get; private set; }

    /// <summary>Reviewer identifier, or the name of the automated policy that decided.</summary>
    public string? DecidedByName { get; private set; }

    public VerificationStatus FromStatus { get; private set; }

    public VerificationStatus ToStatus { get; private set; }

    public VerificationDecisionMode DecisionMode { get; private set; }

    public VerificationRejectionReason? RejectionReason { get; private set; }

    /// <summary>
    /// What the person was told, the note for the team, or both as <see cref="Entry"/> puts them together. For staff:
    /// what the person was told, they read on the request.
    /// </summary>
    public string? Notes { get; private set; }

    public DateTimeOffset DecidedAt { get; private set; }

    /// <summary>
    /// Whether this is the person answering a reviewer (23 Dec 2026). The one step here that nobody decided, and the
    /// one whose <see cref="Notes"/> are the person's own words.
    /// </summary>
    public bool IsAnswer =>
        FromStatus == VerificationStatus.NeedMoreInfo && ToStatus == VerificationStatus.Pending;

    private VerificationReview() { }

    private VerificationReview(
        VerificationReviewId id,
        VerificationRequestId requestId,
        VerificationStatus fromStatus,
        VerificationStatus toStatus,
        VerificationDecisionMode decisionMode,
        DateTimeOffset decidedAt) : base(id)
    {
        RequestId = requestId;
        FromStatus = fromStatus;
        ToStatus = toStatus;
        DecisionMode = decisionMode;
        DecidedAt = decidedAt;
    }

    internal static VerificationReview ByReviewer(
        VerificationRequestId requestId,
        UserId reviewerId,
        string? reviewerName,
        VerificationStatus fromStatus,
        VerificationStatus toStatus,
        VerificationRejectionReason? rejectionReason,
        string? notes,
        DateTimeOffset decidedAt)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        ArgumentNullException.ThrowIfNull(reviewerId);

        return new VerificationReview(
            VerificationReviewId.New(), requestId, fromStatus, toStatus,
            VerificationDecisionMode.ManualReview, decidedAt)
        {
            ReviewerId = reviewerId,
            DecidedByName = Truncate(reviewerName, MaxReviewerNameLength),
            RejectionReason = rejectionReason,
            Notes = Truncate(notes, MaxNotesLength)
        };
    }

    internal static VerificationReview ByRule(
        VerificationRequestId requestId,
        string ruleName,
        VerificationStatus fromStatus,
        VerificationStatus toStatus,
        VerificationDecisionMode decisionMode,
        VerificationRejectionReason? rejectionReason,
        string? notes,
        DateTimeOffset decidedAt)
    {
        ArgumentNullException.ThrowIfNull(requestId);

        return new VerificationReview(
            VerificationReviewId.New(), requestId, fromStatus, toStatus, decisionMode, decidedAt)
        {
            DecidedByName = Truncate(
                Guard.Against.NullOrWhiteSpace(ruleName, nameof(ruleName)), MaxReviewerNameLength),
            RejectionReason = rejectionReason,
            Notes = Truncate(notes, MaxNotesLength)
        };
    }

    /// <summary>
    /// What the person was told and the reviewer's note for the team, as the one entry that keeps both (24 Dec 2026).
    /// <para>
    /// The note is announced as one. Staff read the entry as it stands, and would otherwise take the note for something
    /// that the person knows.
    /// </para>
    /// </summary>
    internal static string? Entry(string? told, string? note)
    {
        var said = Truncate(told, MaxNotesLength);
        var forTheTeam = string.IsNullOrWhiteSpace(note) ? null : $"Note for the team: {note.Trim()}";

        return said is null || forTheTeam is null ? said ?? forTheTeam : $"{said}\n\n{forTheTeam}";
    }

    /// <summary>
    /// Whether an entry has room for both. The end of one that is too long is cut off, so the reviewer has to be asked
    /// first.
    /// </summary>
    internal static bool HasRoomFor(string? told, string? note) =>
        (Entry(told, note)?.Length ?? 0) <= MaxNotesLength;

    /// <summary>A note may repeat what the member sent, so it goes with it.</summary>
    internal void ForgetNotes() => Notes = null;

    /// <summary>The name goes; <see cref="ReviewerId"/> still says it was one person and not another.</summary>
    internal void ForgetReviewer(string name) =>
        DecidedByName = Truncate(Guard.Against.NullOrWhiteSpace(name, nameof(name)), MaxReviewerNameLength);

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
