namespace Diaspora.Contracts.Trust.V1.Verification;

/// <summary>
/// Read access to the checks a member or a page has passed, for modules that compose after Trust (24 Dec 2026).
/// <para>
/// <b>So that nobody has to prove the same thing twice.</b> A landlord or a seller who trades as themselves is checked
/// as a person. Somebody whose identity Trust had approved already was told to send their papers again, because a
/// module could ask for a check and had no way to learn that one stands.
/// </para>
/// <para>
/// <b>And so that a page keeps what it has proven.</b> It can be checked again, and it keeps one case. Its badge goes
/// with the last approved check on it, which only Trust can name.
/// </para>
/// <para>
/// <b>Read only, and apart from <c>ITrustVerificationSubmission</c> on purpose.</b> Asking still answers with a case and
/// never with a decision. This says what was decided before, and nothing here can decide anything.
/// </para>
/// <para>
/// Whether somebody has been checked is theirs to show. A module asks about the member who is acting, for something
/// they have asked it to do, and passes the answer to nobody else.
/// </para>
/// </summary>
public interface IMemberVerificationReader
{
    /// <summary>
    /// The approved check of this kind that the member holds on themselves, or null when none stands. A check on
    /// something they run is not one. Of several, the one that will stand longest.
    /// </summary>
    /// <param name="memberUserId">The member.</param>
    /// <param name="verificationType">Trust's <c>VerificationType</c> name, as on a submission.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    Task<StandingVerification?> FindStandingAsync(
        Guid memberUserId, string verificationType, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether an approved check that verifies the member as a person stands now. Which kinds do is Trust's to decide, so
    /// it answers and nobody else keeps a list (2 Jan 2027).
    /// <para>
    /// For whoever hears that one was approved or withdrawn. The news of two checks can arrive in either order, and each
    /// message tells how things were when it was written.
    /// </para>
    /// </summary>
    /// <param name="memberUserId">The member.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    Task<bool> IsVerifiedAsync(Guid memberUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The approved check on this page, whoever asked for it, or null when none stands. Of several, the one that will
    /// stand longest, and of two that last as long, the one decided last. Never one on its name alone, which says nothing
    /// about who is behind the page: <see cref="IPageNameChecks"/> answers for that.
    /// </summary>
    /// <param name="subjectId">What the page was submitted as: the <c>SubjectId</c> of its checks.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    Task<StandingVerification?> FindStandingOnPageAsync(
        Guid subjectId, CancellationToken cancellationToken = default);
}

/// <summary>A check that Trust approved and that has neither run out nor been withdrawn.</summary>
public sealed record StandingVerification
{
    /// <summary>
    /// Trust's identifier for the case. Store it: a module knows by it that a withdrawal is about this check.
    /// </summary>
    public required Guid VerificationId { get; init; }

    /// <summary>Trust's name for the kind of check, as its events spell it.</summary>
    public required string VerificationType { get; init; }

    /// <summary>When Trust approved it.</summary>
    public required DateTimeOffset ApprovedAt { get; init; }

    /// <summary>When it runs out. Null when it does not.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
