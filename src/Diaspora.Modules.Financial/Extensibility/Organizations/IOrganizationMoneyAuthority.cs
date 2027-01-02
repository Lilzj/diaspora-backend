namespace Diaspora.Modules.Financial.Extensibility.Organizations;

/// <summary>
/// Who may see an organization's money, and who may take it out (owner, 1 Jan 2027).
/// <para>
/// Asked of whoever owns the roles, because this module knows an organization only as the owner of an account. Every
/// question names the person. A notice and an account deletion ask as well, and nobody is signed in then.
/// </para>
/// </summary>
public interface IOrganizationMoneyAuthority
{
    /// <summary>What one person may do with an organization's money, or null when it is not theirs to see.</summary>
    Task<OrganizationMoneyRights?> FindAsync(
        Guid organizationId, Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Everybody who may see it.</summary>
    Task<IReadOnlyList<Guid>> FindPeopleAsync(Guid organizationId, CancellationToken cancellationToken = default);

    /// <summary>What these organizations are called. One that cannot be found is left out.</summary>
    Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default);
}

/// <summary>What one person may do with an organization's money. Whoever has this can see it.</summary>
/// <param name="OrganizationName">What the organization is called.</param>
/// <param name="MayTakeOut">Whether they may move it into their own wallet.</param>
/// <param name="IsSuspended">Whether staff have suspended the organization. Its money stays where it is until then.</param>
public sealed record OrganizationMoneyRights(string OrganizationName, bool MayTakeOut, bool IsSuspended);

/// <summary>
/// What is answered when nothing implements <see cref="IOrganizationMoneyAuthority"/>: nobody may see an organization's
/// money. Registered by hand, for the reason that <c>DenyingCampaignOrganizerAuthority</c> is.
/// </summary>
public sealed class DenyingOrganizationMoneyAuthority : IOrganizationMoneyAuthority
{
    public Task<OrganizationMoneyRights?> FindAsync(
        Guid organizationId, Guid userId, CancellationToken cancellationToken = default) =>
        Task.FromResult<OrganizationMoneyRights?>(null);

    public Task<IReadOnlyList<Guid>> FindPeopleAsync(
        Guid organizationId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task<IReadOnlyDictionary<Guid, string>> FindNamesAsync(
        IReadOnlyCollection<Guid> organizationIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
}
