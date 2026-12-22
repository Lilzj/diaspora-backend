using Diaspora.Contracts.Providers.V1;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Providers.Application.Privacy;

/// <summary>
/// The businesses a member must hand over before their account can be deleted (22 Dec 2026, PR 4b): one
/// they are the only owner of, with other people on its team.
/// <para>
/// <b>Neither thing the erasure could do is right.</b> A provider keeps at least one owner, so the member
/// cannot be taken off it; and closing it would shut a business other people work in. A second owner clears
/// it, and so does the owner closing it themselves, as with an employer.
/// </para>
/// </summary>
public sealed class ProviderOwnershipBlockers : IAccountDeletionBlockerProvider
{
    private readonly IProviderMembership _providers;

    public ProviderOwnershipBlockers(IProviderMembership providers) => _providers = providers;

    public string Module => ProvidersModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var blockers = new List<AccountDeletionBlocker>();

        foreach (var provider in await _providers.ListWithTeamsAsync(member, cancellationToken))
        {
            if (provider.IsDeleted
                || provider.Status is ProviderStatus.Closed or ProviderStatus.Archived
                || provider.Members.Count <= 1)
            {
                continue;
            }

            var owners = provider.Members
                .Where(candidate => candidate.Role == ProviderRole.Owner)
                .Select(candidate => candidate.UserId)
                .ToList();

            if (owners.Count != 1 || owners[0] != member)
            {
                continue;
            }

            var name = provider.Name.Value;

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.OwnsProviderWithMembers,
                $"You are the only owner of {name}, and other people help run it. Make one of them an owner, or close it, first.",
                provider.Id.Value,
                name));
        }

        return blockers;
    }
}
