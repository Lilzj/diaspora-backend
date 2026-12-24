namespace Diaspora.Modules.Marketplace.Contracts.V1.Requests;

/// <summary>
/// Publishes a listing, or puts back one that ran out, or that was archived and restored. It is the same
/// listing: its offers and whoever saved it are still there.
/// </summary>
public sealed record PublishListingRequest
{
    /// <summary>
    /// Whether it starts taking offers and reservations at once. False publishes it visible but
    /// shut — the shop that wants tomorrow's drop seen today.
    /// </summary>
    public bool ActivateImmediately { get; init; } = true;

    /// <summary>
    /// When it should stop being offered. When omitted, a date that is still ahead is kept, and a listing without
    /// one gets the deployment default, counted from today.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
