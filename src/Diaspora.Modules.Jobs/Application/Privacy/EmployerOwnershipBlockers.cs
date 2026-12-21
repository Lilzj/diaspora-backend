using Diaspora.Modules.Jobs.Domain.Employers;
using Diaspora.Modules.Jobs.Domain.Enums;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Jobs.Application.Privacy;

/// <summary>
/// The employers a member must hand over before their account can be deleted (21 Dec 2026): one they
/// are the only owner of, with other members in it.
/// <para>
/// <b>An employer is an organization too.</b> Its members recruit under it, and an employer whose only
/// owner had gone would leave them unable to change it, add anybody or close it: only an owner may.
/// An employer with a second owner refuses nothing, nor does one its owner already closed, nor one
/// with nobody in it but the member.
/// </para>
/// </summary>
public sealed class EmployerOwnershipBlockers : IAccountDeletionBlockerProvider
{
    private readonly IEmployerProfileRepository _employers;

    public EmployerOwnershipBlockers(IEmployerProfileRepository employers) => _employers = employers;

    public string Module => JobsModuleMetadata.Name;

    public async Task<IReadOnlyList<AccountDeletionBlocker>> FindAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var blockers = new List<AccountDeletionBlocker>();

        foreach (var employer in await _employers.GetForMemberAsync(member, cancellationToken))
        {
            if (employer.IsDeleted || employer.Status == EmployerStatus.Closed || employer.Members.Count <= 1)
            {
                continue;
            }

            var owners = employer.Members
                .Where(candidate => candidate.Role == EmployerMemberRole.Owner)
                .Select(candidate => candidate.UserId)
                .ToList();

            if (owners.Count != 1 || owners[0] != member)
            {
                continue;
            }

            var name = employer.Identity.DisplayName;

            blockers.Add(new AccountDeletionBlocker(
                Module,
                AccountDeletionBlockerKind.OwnsEmployerWithMembers,
                $"You are the only owner of {name}, and other members recruit for it. Make one of them an owner, or close it, first.",
                employer.Id.Value,
                name));
        }

        return blockers;
    }
}
