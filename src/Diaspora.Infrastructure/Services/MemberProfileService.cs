using Diaspora.Application.Identity.Abstractions;
using Diaspora.Application.Identity.Authorization;
using Diaspora.Contracts.Authorization;
using Diaspora.Domain.Identity.Repositories;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Infrastructure.Services;

/// <summary>
/// Answers <see cref="IMemberProfileService"/> from the identity store.
/// <para>
/// <b>This is the implementation B13 was waiting for.</b> Its
/// <c>IConversationParticipantDirectory</c> shipped with an identifier-only default and nothing
/// ever replaced it, so every conversation on the platform came back with a counterparty carrying
/// no name and the client rendered every thread as "Unknown".
/// </para>
/// <para>
/// It lives here because identity's users live here. A module reaching down for them would invert
/// the layering; the kernel port is the sanctioned direction, and it is the same one
/// <c>AccountStandingPolicies</c> takes to <see cref="ITrustService"/>.
/// </para>
/// <para>
/// <b>An erased member is answered, not left out (21 Dec 2026).</b> Erasure soft-deletes the account,
/// and the read this service used kept the soft-delete filter, so an erased member resolved to nobody:
/// Community showed no name and Conversations "Unknown" beside messages the other person had kept on
/// purpose. It now reads <see cref="IErasedAccounts"/>, which finds them, and answers
/// <see cref="MemberProfile.Erased"/>.
/// </para>
/// </summary>
public sealed class MemberProfileService : IMemberProfileService
{
    private readonly IErasedAccounts _accounts;
    private readonly IAvatarUrlResolver? _avatars;

    /// <param name="accounts">The identity store's read that finds erased accounts too.</param>
    /// <param name="avatars">
    /// The host's Media address for a stored photo. Optional: a composition without Media
    /// answers names alone, and a photo it cannot address is left null rather than guessed.
    /// </param>
    public MemberProfileService(IErasedAccounts accounts, IAvatarUrlResolver? avatars = null)
    {
        _accounts = accounts;
        _avatars = avatars;
    }

    public bool IsAvailable => true;

    public async Task<IReadOnlyDictionary<Guid, MemberProfile>> ResolveAsync(
        IReadOnlyCollection<UserId> userIds,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(userIds);

        // One round trip. A page of twenty conversations must not be twenty queries.
        var users = await _accounts.GetByIdsIncludingErasedAsync(userIds, cancellationToken);

        var profiles = new Dictionary<Guid, MemberProfile>(users.Count);

        foreach (var user in users)
        {
            // An erased account is "Deleted member" and nothing more (21 Dec 2026). Asked first, because
            // it is also soft-deleted.
            if (user.IsAnonymized)
            {
                profiles[user.Id.Value] = MemberProfile.Erased(user.Id.Value);
                continue;
            }

            // Identifiers with no member are simply absent. "This is not a person" is a fact a caller
            // needs — it is what lets a conversation addressed to something that is not one be
            // refused — and a row saying "Unknown" would hide it. A soft-deleted account that is not
            // an erased one is the same answer the filtered read always gave.
            //
            // A member waiting to be deleted is absent too (21 Dec 2026): the account disappears when
            // the deletion is asked for, not when the erasure runs, so their name and photo stop being
            // served and nobody can start a conversation with them. Signing in brings both back.
            if (user.IsDeleted || user.IsDeletionScheduled)
            {
                continue;
            }

            profiles[user.Id.Value] = new MemberProfile
            {
                UserId = user.Id.Value,
                DisplayName = user.FullName.Value,

                AvatarUrl = _avatars?.Resolve(user.Avatar?.StorageKey),

                // Through the one function that projects Identity's states onto tiers, so a
                // suspended or locked member — Limited there — is never reported verified.
                IsVerified = AccessTierMap.ToTier(user.AccessState) == AccessTier.Verified,

                CountryOfResidence = user.CountryOfResidence?.Value
            };
        }

        return profiles;
    }
}
