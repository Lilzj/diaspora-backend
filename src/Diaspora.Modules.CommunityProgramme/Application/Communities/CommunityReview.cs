using Diaspora.Application.Abstractions;
using Diaspora.Modules.CommunityProgramme.Application.Services;
using Diaspora.Modules.CommunityProgramme.Contracts.V1.Responses;
using Diaspora.Modules.CommunityProgramme.Domain.Errors;
using Diaspora.Modules.CommunityProgramme.Domain.Repositories;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.CommunityProgramme.Application.Communities;

// ─────────────────────────────────────────────────────────────────────────────────────────────────
// The review queue for new communities.
//
// A member who starts a community is told "Diaspora reviews new communities before anyone else can
// find or join them", and the community is proposed Pending. `POST /communities/{idOrSlug}/open`
// takes it out of Pending, platform administrators only — but until this query nothing could find
// a Pending community to open: the directory lists only Active and Suspended ones, and no endpoint
// listed the rest. So every community a member started waited for a review nobody could reach.
// This is the list the staff console reads to show them, oldest first, with who proposed each one.
// ─────────────────────────────────────────────────────────────────────────────────────────────────

/// <summary>The communities waiting for a Diaspora administrator to open them.</summary>
[RequirePermission(CommunityProgrammePermissions.Read)]
public sealed record ListPendingCommunitiesQuery : IQuery<IReadOnlyList<PendingCommunityResponse>>
{
    /// <summary>The most to return, from 1 to <see cref="MaximumLimit"/>.</summary>
    public int Limit { get; init; } = DefaultLimit;

    public const int DefaultLimit = 50;
    public const int MaximumLimit = 100;
}

public sealed class ListPendingCommunitiesQueryHandler
    : IQueryHandler<ListPendingCommunitiesQuery, IReadOnlyList<PendingCommunityResponse>>
{
    private readonly ICommunityRepository _communities;
    private readonly ICommunityMembershipRepository _memberships;
    private readonly CommunityProgrammeAccessService _access;
    private readonly IMemberProfileService _profiles;

    public ListPendingCommunitiesQueryHandler(
        ICommunityRepository communities,
        ICommunityMembershipRepository memberships,
        CommunityProgrammeAccessService access,
        IMemberProfileService profiles)
    {
        _communities = communities;
        _memberships = memberships;
        _access = access;
        _profiles = profiles;
    }

    public async Task<Result<IReadOnlyList<PendingCommunityResponse>>> Handle(
        ListPendingCommunitiesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        // The same line opening draws: deciding which communities open is administrative, not a
        // moderator's side effect (see CommunityProgrammeAccessService.IsPlatformAdministrator).
        if (!_access.IsPlatformAdministrator)
        {
            return Result.Failure<IReadOnlyList<PendingCommunityResponse>>(
                CommunityErrors.PlatformAdministratorsOnly);
        }

        var limit = Math.Clamp(query.Limit, 1, ListPendingCommunitiesQuery.MaximumLimit);
        var pending = await _communities.ListPendingAsync(limit, cancellationToken);

        // One owner read per row. The queue is small by design, as the deletion queue's is.
        var owners = new Dictionary<Guid, UserId>(pending.Count);

        foreach (var community in pending)
        {
            var owner = await _memberships.FindOwnerAsync(community.Id, cancellationToken);

            if (owner is not null)
            {
                owners[community.Id.Value] = owner.MemberId;
            }
        }

        var names = owners.Count == 0
            ? new Dictionary<Guid, MemberProfile>()
            : await _profiles.ResolveAsync(owners.Values.Distinct().ToList(), cancellationToken);

        var items = pending
            .Select(community =>
            {
                var hasOwner = owners.TryGetValue(community.Id.Value, out var owner);

                return new PendingCommunityResponse
                {
                    Community = CommunityMapper.ToResponse(community),
                    OwnerUserId = hasOwner ? owner!.Value : null,
                    // Null rather than the identifier when the kernel would not say: a screen
                    // that printed a Guid where a name belongs says "a member" instead.
                    OwnerName = hasOwner && names.TryGetValue(owner!.Value, out var profile)
                        ? profile.DisplayName
                        : null
                };
            })
            .ToList();

        return Result.Success<IReadOnlyList<PendingCommunityResponse>>(items);
    }
}
