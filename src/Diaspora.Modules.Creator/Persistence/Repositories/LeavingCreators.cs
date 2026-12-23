using Diaspora.Modules.Creator.Domain.Creators;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Creator.Persistence.Repositories;

/// <summary>
/// Creators whose account is waiting to be deleted, for the directory and for both kinds of ranking
/// (23 Dec 2026). Written once, so that a creator missing from the directory is not found on a board.
/// </summary>
internal static class LeavingCreators
{
    /// <summary>Leaves them out. With nobody waiting the query is returned as it came.</summary>
    public static IQueryable<CreatorProfile> WithoutLeaving(
        this IQueryable<CreatorProfile> creators, IReadOnlyList<UserId> leaving)
    {
        if (leaving.Count == 0)
        {
            return creators;
        }

        var members = leaving.Select(member => member.Value).ToList();

        return creators.Where(creator => !members.Contains(creator.UserId));
    }
}
