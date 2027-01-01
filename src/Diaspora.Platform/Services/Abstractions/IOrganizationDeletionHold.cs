namespace Diaspora.Platform.Services.Abstractions;

/// <summary>
/// Says what has to be settled before an organization is deleted (1 Jan 2027).
/// <para>
/// <b>Why the platform declares it.</b> The module that keeps organizations knows nothing about money, and the one that
/// keeps the money references no other. So the first asks, and whoever holds something for an organization answers.
/// </para>
/// <para>
/// A look and nothing else: it must not open a wallet for an organization that never had one.
/// </para>
/// </summary>
public interface IOrganizationDeletionHold
{
    /// <summary>
    /// What is in the way and what to do about it, in a sentence for whoever asked to delete it. Null when nothing is.
    /// </summary>
    Task<string?> FindAsync(Guid organizationId, CancellationToken cancellationToken = default);
}
