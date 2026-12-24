namespace Diaspora.Contracts.Trust.V1.Verification;

/// <summary>
/// Whether a person has read the name on a page, for the modules whose pages carry a badge (24 Dec 2026).
/// <para>
/// <b>A badge stands beside a name, so an approval speaks for the name it was given under.</b> A check on the page
/// itself covers the name that was sent with it. A page that rests on its owner's identity check is covered while it
/// shows the name that was compared with their passport. Any other name gets a check of its own, of the kind
/// <c>PageName</c>, and nobody sends their papers again for it.
/// </para>
/// <para>
/// Who stands behind the page is another question, and <see cref="IMemberVerificationReader"/> answers that one.
/// </para>
/// </summary>
public interface IPageNameChecks
{
    /// <summary>
    /// How far the reading of this name on this page has come, or null when nobody has been asked to read it.
    /// Capital letters count: a name spelt otherwise is another name.
    /// </summary>
    /// <param name="subjectId">What the page is submitted as: the <c>SubjectId</c> of its checks.</param>
    /// <param name="name">What a reader sees, as it is sent with a check.</param>
    /// <param name="ownerUserId">Whoever runs the page.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    Task<PageNameCheck?> FindAsync(
        Guid subjectId, string name, Guid ownerUserId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The page waits for this name now. Takes every other name of it off the reviewers' list, so that nobody reads one
    /// that is gone, and tells nobody. One that has been decided, that is being investigated or that is under appeal
    /// stays.
    /// </summary>
    /// <param name="subjectId">What the page is submitted as: the <c>SubjectId</c> of its checks.</param>
    /// <param name="name">What a reader sees. Null for a page that asks for no badge, and so has no name to read.</param>
    /// <param name="cancellationToken">Stops it.</param>
    Task TakeBackOthersAsync(Guid subjectId, string? name, CancellationToken cancellationToken = default);
}

/// <summary>What became of the question whether a page may show a name.</summary>
public sealed record PageNameCheck
{
    /// <summary>The check that answers it, or that will.</summary>
    public required Guid VerificationId { get; init; }

    public required PageNameState State { get; init; }

    /// <summary>When it was decided. When it was asked, for one that is not.</summary>
    public required DateTimeOffset At { get; init; }

    /// <summary>What the reviewer wrote for the owner of the page, if anything.</summary>
    public string? Reason { get; init; }
}

/// <summary>How far the reading of a name has come.</summary>
public enum PageNameState
{
    /// <summary>It is with the reviewers, or they asked its owner for more.</summary>
    Waiting = 0,

    /// <summary>A person has read it, and it may stand beside a badge.</summary>
    Read = 1,

    /// <summary>The reviewers did not accept it.</summary>
    Refused = 2,

    /// <summary>It was accepted, and that was taken back.</summary>
    Withdrawn = 3,

    /// <summary>Part of what it needs is there. That gives nothing until the rest is.</summary>
    AcceptedInPart = 4
}
