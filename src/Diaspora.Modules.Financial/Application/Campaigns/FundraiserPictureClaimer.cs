using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Results;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// Keeps the pictures on a fundraiser and on its updates for as long as they show them (23 Dec 2026).
/// <para>
/// <b>An upload nothing has claimed is deleted after two days.</b> Nothing claimed these, so every fundraiser lost its
/// pictures two days after they were uploaded, and nobody saw an error.
/// </para>
/// <para>
/// <b>The fundraiser holds its cover, and the cause it opened holds nothing.</b> Both show the same picture, and a file
/// belongs to one thing. The cause takes the new cover in the save that changes it, so it never shows one that was let
/// go of.
/// </para>
/// <para>Who may open them is <see cref="FundraiserAudience"/>'s to say.</para>
/// </summary>
public sealed class FundraiserPictureClaimer
{
    private readonly IFileClaims _files;

    public FundraiserPictureClaimer(IFileClaims files) => _files = files;

    /// <summary>Claims the pictures of a new fundraiser, before it is saved and in the same save.</summary>
    /// <returns>The refusal, when one of them is not the member's own upload. Do not save it then.</returns>
    public Task<Result> ClaimAsync(
        Campaign fundraiser, Guid memberId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fundraiser);

        return _files.ClaimWithRowAsync(
            memberId,
            MediaOwnerType.Fundraiser,
            fundraiser.Id.Value,
            FundraiserPictures.Of(fundraiser),
            cancellationToken);
    }

    /// <summary>
    /// Claims what an edit added to a fundraiser and lets go of what it took off, before it is saved and in the same
    /// save.
    /// <para>
    /// <b>Only what was added has to be the member's own upload.</b> Several people may run an organisation's
    /// fundraiser, and an edit sends back the pictures that are there already, whoever put them on it.
    /// </para>
    /// </summary>
    /// <param name="fundraiser">As it is after the edit.</param>
    /// <param name="shownBefore">The pictures it named before the edit, from <see cref="FundraiserPictures"/>.</param>
    /// <param name="memberId">Who edits it.</param>
    /// <param name="cancellationToken">The usual.</param>
    /// <returns>The refusal, when one that was added is not their own upload. Do not save the edit then.</returns>
    public async Task<Result> ClaimChangesAsync(
        Campaign fundraiser,
        IReadOnlyDictionary<Guid, string> shownBefore,
        Guid memberId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fundraiser);
        ArgumentNullException.ThrowIfNull(shownBefore);

        var shown = FundraiserPictures.Of(fundraiser);
        var added = shown
            .Where(picture => !shownBefore.ContainsKey(picture.Key))
            .ToDictionary(picture => picture.Key, picture => picture.Value);

        var claimed = await _files.ClaimWithRowAsync(
            memberId, MediaOwnerType.Fundraiser, fundraiser.Id.Value, added, cancellationToken);

        if (claimed.IsSuccess)
        {
            await _files.ReleaseWithRowAsync(
                MediaOwnerType.Fundraiser, fundraiser.Id.Value, shown.Keys, cancellationToken);
        }

        return claimed;
    }

    /// <summary>Claims the pictures of a new update, before it is saved and in the same save.</summary>
    /// <returns>The refusal, when one of them is not the author's own upload. Do not save it then.</returns>
    public Task<Result> ClaimAsync(CampaignUpdate update, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        return _files.ClaimWithRowAsync(
            update.AuthorUserId,
            MediaOwnerType.FundraiserUpdate,
            update.Id.Value,
            FundraiserPictures.Of(update),
            cancellationToken);
    }

    /// <summary>
    /// Deletes the pictures of these fundraisers and updates for good, for the erasure of whoever ran them: the stored
    /// files first, and what is recorded about them with the caller's save.
    /// </summary>
    public async Task EraseAsync(
        IEnumerable<Campaign> fundraisers,
        IEnumerable<CampaignUpdate> updates,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fundraisers);
        ArgumentNullException.ThrowIfNull(updates);

        foreach (var fundraiser in fundraisers)
        {
            await _files.EraseForOwnerAsync(MediaOwnerType.Fundraiser, fundraiser.Id.Value, cancellationToken);
        }

        foreach (var update in updates)
        {
            await _files.EraseForOwnerAsync(MediaOwnerType.FundraiserUpdate, update.Id.Value, cancellationToken);
        }
    }
}
