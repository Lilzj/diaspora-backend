using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Media.Domain.Assets;

/// <summary>
/// The files members uploaded for an appeal (24 Dec 2026). A role of its own for the reason
/// <see cref="IMediaAssetsForErasure"/> is one; the asset repository answers this too.
/// </summary>
public interface IMediaAssetsForAppeal
{
    /// <summary>How many a member has uploaded that no appeal has taken.</summary>
    Task<int> CountWaitingAsync(UserId userId, CancellationToken cancellationToken = default);
}
