using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.CommunityLife.Domain.Invitations;

/// <summary>How the module reads and writes invitation links.</summary>
public interface IOrganizationInvitationLinkRepository
{
    Task<OrganizationInvitationLink?> GetAsync(
        OrganizationInvitationLinkId id, CancellationToken cancellationToken = default);

    /// <summary>The link a code opens, whether or not it still does.</summary>
    Task<OrganizationInvitationLink?> FindByCodeAsync(
        InvitationCode code, CancellationToken cancellationToken = default);

    /// <summary>
    /// Who used a link, asked by whoever was just refused a save over it. What that save held is let go
    /// first: it says that they used it, and the next save in the request would try to write it again.
    /// </summary>
    Task<UserId?> FindWhoWasFirstAsync(
        OrganizationInvitationLinkId id, CancellationToken cancellationToken = default);

    /// <summary>
    /// The links somebody could open now, newest first. Not paged: what an organization may make in a day
    /// bounds how many there can be.
    /// </summary>
    Task<IReadOnlyList<OrganizationInvitationLink>> ListOpenAsync(
        OrganizationId organizationId, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// How many people an organization has invited since then: every link it made, whatever became of it, and
    /// everybody it invited by name. Somebody who came in by one of the links is counted once.
    /// </summary>
    Task<int> CountInvitedSinceAsync(
        OrganizationId organizationId, DateTimeOffset since, CancellationToken cancellationToken = default);

    Task AddAsync(OrganizationInvitationLink link, CancellationToken cancellationToken = default);

    void Update(OrganizationInvitationLink link);

    /// <summary>Marks one batch of the links that ended before then for deletion, and says how many.</summary>
    Task<int> RemoveEndedAsync(
        DateTimeOffset before, int batchSize, CancellationToken cancellationToken = default);
}
