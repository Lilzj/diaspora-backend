using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using Diaspora.Platform.Services.Abstractions;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// Who may open the pictures on a fundraiser: whoever may open the fundraiser and reads it with its pictures
/// (23 Dec 2026).
/// <para>
/// <b>Until then only the member who uploaded one could.</b> Everybody else opened the page and was refused the picture
/// on it.
/// </para>
/// <para>
/// <b>The page's own rules, asked again and not written again.</b> A draft shows its pictures to whoever runs it, one
/// that staff took down does the same from that moment, and one whose organiser is waiting for their account to be
/// deleted shows none.
/// </para>
/// </summary>
public sealed class FundraiserAudience : IFileAudience
{
    private readonly ICampaignRepository _fundraisers;
    private readonly CampaignAccessService _access;
    private readonly LeavingFundraisers _leaving;

    public FundraiserAudience(
        ICampaignRepository fundraisers, CampaignAccessService access, LeavingFundraisers leaving)
    {
        _fundraisers = fundraisers;
        _access = access;
        _leaving = leaving;
    }

    public MediaOwnerType OwnerType => MediaOwnerType.Fundraiser;

    public async Task<bool> IncludesCallerAsync(
        Guid ownerId, string role, CancellationToken cancellationToken = default) =>
        role is MediaReferenceRoles.Cover or MediaReferenceRoles.Gallery
        && await _fundraisers.GetForReadAsync(CampaignId.From(ownerId), cancellationToken) is { } fundraiser
        && await SeesPicturesAsync(fundraiser, cancellationToken);

    /// <summary>Whether whoever is asking reads this fundraiser, and with its pictures.</summary>
    public async Task<bool> SeesPicturesAsync(Campaign fundraiser, CancellationToken cancellationToken) =>
        await _access.CanSeeAsync(fundraiser, cancellationToken)
        && !await _leaving.HidesPicturesAsync(fundraiser, cancellationToken);
}

/// <summary>
/// Who may open the pictures of an update: whoever may open those of its fundraiser, and only whoever runs that once
/// the update was withdrawn (23 Dec 2026).
/// </summary>
public sealed class FundraiserUpdateAudience : IFileAudience
{
    private readonly ICampaignUpdateRepository _updates;
    private readonly ICampaignRepository _fundraisers;
    private readonly FundraiserAudience _audience;
    private readonly CampaignAccessService _access;

    public FundraiserUpdateAudience(
        ICampaignUpdateRepository updates,
        ICampaignRepository fundraisers,
        FundraiserAudience audience,
        CampaignAccessService access)
    {
        _updates = updates;
        _fundraisers = fundraisers;
        _audience = audience;
        _access = access;
    }

    public MediaOwnerType OwnerType => MediaOwnerType.FundraiserUpdate;

    public async Task<bool> IncludesCallerAsync(
        Guid ownerId, string role, CancellationToken cancellationToken = default) =>
        role is MediaReferenceRoles.Gallery
        && await _updates.GetForReadAsync(CampaignUpdateId.From(ownerId), cancellationToken) is { } update
        && await _fundraisers.GetForReadAsync(update.CampaignId, cancellationToken) is { } fundraiser
        && await _audience.SeesPicturesAsync(fundraiser, cancellationToken)
        && (!update.IsWithdrawn
            || await _access.CanManageAsync(fundraiser, _access.CallerOrNull(), cancellationToken));
}
