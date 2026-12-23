using Diaspora.SharedKernel.Identity;

namespace Diaspora.Platform.Operations.Privacy;

/// <summary>
/// Everybody who has asked for their account to be deleted and is waiting for it (23 Dec 2026), for
/// whatever decides what the public may see.
/// <para>
/// <b>The promise it keeps.</b> A member who asks is told that their account is hidden straight away, and has
/// thirty days in which signing in takes the request back. What the erasure will take away at the end is out
/// of public sight from the next request on; what it keeps in public stays, without a name.
/// </para>
/// <para>
/// <b>Asked when something is read. Nothing is changed when somebody asks.</b> A status switched on that day
/// would have to be switched back when they sign in, for every row of every module, and a row that was missed
/// would be lost to somebody who never left. Reading differently cannot lose anything.
/// </para>
/// <para>
/// <b>What a module does with it.</b> It leaves these members' things out where it already decides what the
/// public may see, and answers a direct link as it does for something deleted, never with the reason. Staff
/// still find them, and so does anybody who has the thing on their own record: a buyer with a reservation, a
/// viewing that is booked. The condition is added only when there is somebody in the list, so with nobody
/// waiting a query is the one it always was.
/// </para>
/// </summary>
public interface ILeavingMembers
{
    /// <summary>
    /// Everybody whose deletion is scheduled, one that is due or running included. Nobody already erased:
    /// what they left in public is what the erasure decided to keep there.
    /// </summary>
    Task<IReadOnlyList<UserId>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Whether this member is one of them.</summary>
    Task<bool> IncludesAsync(UserId userId, CancellationToken cancellationToken = default);
}
