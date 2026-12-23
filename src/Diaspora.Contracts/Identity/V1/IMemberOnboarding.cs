namespace Diaspora.Contracts.Identity.V1;

/// <summary>
/// Whether somebody has finished joining (23 Dec 2026).
/// <para>
/// <b>Finished means a confirmed phone number.</b> Until then jobs, homes and the marketplace are shut. From then
/// on they can be looked through, saved and asked about, and what is still shut is opened by a check that the
/// member can ask for themselves.
/// </para>
/// <para>
/// <b>Stopping an account does not undo that somebody joined.</b> One that is suspended, locked or closed counts
/// as what it was before.
/// </para>
/// <para>
/// <b>Ask when it is needed, and keep no copy.</b> Recommendations worked it out from the state names that
/// Identity announces and kept the answer. It waited for a name that no state has, so every member counted as
/// still joining; and a kept answer stays wrong for somebody whose account never moves again.
/// </para>
/// </summary>
public interface IMemberOnboarding
{
    /// <summary>False as well when there is no such account.</summary>
    Task<bool> HasCompletedAsync(Guid userId, CancellationToken cancellationToken = default);
}
