namespace Diaspora.Contracts.Moderation.V1;

/// <summary>
/// Whether somebody still has to look at a thing (23 Dec 2026).
/// <para>
/// <b>The case knows whether a review goes on. The content does not.</b> A guide, a job, a file and a business have one
/// hidden state, for something hidden until it is looked at again and for something taken down for good. And a hide is
/// itself a decision: only the owner can ask for another look at it, so once the owner's account is gone nobody will
/// ever lift it. A module that waited for its own state to change would keep both for ever.
/// </para>
/// <para>
/// Asked about things and not about a member, because a case remembers whoever ran an organisation or a business when it
/// was opened, and that may be somebody else by now. Trust answers it.
/// </para>
/// </summary>
public interface IModerationReviews
{
    /// <summary>
    /// Which of these a member of staff still has to decide about. What is not in the answer has been decided, or
    /// nobody was ever going to look at it.
    /// </summary>
    /// <param name="contentType">One of <see cref="ModerationContentTypes"/>.</param>
    /// <param name="contentIds">Identifiers in the module that holds them.</param>
    Task<IReadOnlySet<Guid>> StillOpenAsync(
        string contentType, IReadOnlyCollection<Guid> contentIds, CancellationToken cancellationToken = default);
}
