using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// Shows a fundraiser without the member who runs it while they wait for their account to be deleted
/// (23 Dec 2026).
/// <para>
/// People gave to it, so the erasure keeps the story and what was raised, and takes the member's name, the numbers
/// to reach them on and their pictures off it. It reads that way from the day they ask. One run for an
/// organisation is the organisation's, and so is the name on it.
/// </para>
/// <para>
/// Whoever manages fundraisers for the platform still reads all of it.
/// </para>
/// </summary>
public sealed class LeavingFundraisers
{
    /// <summary>For a name that has to say something. Never that somebody is leaving.</summary>
    private const string NoName = "A member";

    private readonly ICampaignRepository _campaigns;
    private readonly ILeavingMembers _leaving;
    private readonly FinancialAuthorizationService _authorization;

    public LeavingFundraisers(
        ICampaignRepository campaigns, ILeavingMembers leaving, FinancialAuthorizationService authorization)
    {
        _campaigns = campaigns;
        _leaving = leaving;
        _authorization = authorization;
    }

    public async Task<CampaignResponse> ShowAsync(
        Campaign campaign, CampaignResponse response, CancellationToken cancellationToken) =>
        await IsRunByOneAsync(campaign, cancellationToken)
            ? response with
            {
                OrganizerName = NoName,
                BeneficiaryName = IsForWhoeverRunsIt(campaign) ? NoName : response.BeneficiaryName,
                CoverImage = null,
                Gallery = []
            }
            : response;

    public async Task<IReadOnlyList<CampaignUpdateResponse>> ShowAsync(
        Campaign campaign, IReadOnlyList<CampaignUpdateResponse> updates, CancellationToken cancellationToken) =>
        await IsRunByOneAsync(campaign, cancellationToken)
            ? [.. updates.Select(update => update with { AuthorName = NoName, MediaReferences = [] })]
            : updates;

    /// <summary>The causes donations are made to, each of which a fundraiser opened when it was published.</summary>
    public async Task<IReadOnlyList<DonationCauseResponse>> ShowAsync(
        IReadOnlyList<DonationCauseResponse> causes, CancellationToken cancellationToken)
    {
        var leaving = await ListLeavingAsync(cancellationToken);

        if (leaving.Count == 0)
        {
            return causes;
        }

        var theirs = await _campaigns.ListCausesRunByAsync(
            [.. leaving.Select(member => member.Value)], cancellationToken);

        return
        [
            .. causes.Select(cause => theirs.Contains(cause.CauseId)
                ? cause with
                {
                    OrganizerName = NoName,
                    ContactPhone = null,
                    ContactWhatsapp = null,
                    MediaReference = null
                }
                : cause)
        ];
    }

    /// <summary>What somebody wrote with a gift goes with their account. The gift is the fundraiser's record.</summary>
    public async Task<IReadOnlyList<CampaignSupporterResponse>> ShowAsync(
        IReadOnlyList<CampaignSupporterResponse> supporters, CancellationToken cancellationToken)
    {
        var leaving = await ListLeavingAsync(cancellationToken);

        return leaving.Count == 0
            ? supporters
            :
            [
                .. supporters.Select(supporter => leaving.Any(member => member.Value == supporter.UserId)
                    ? supporter with { Message = null }
                    : supporter)
            ];
    }

    private async Task<bool> IsRunByOneAsync(Campaign campaign, CancellationToken cancellationToken) =>
        campaign.OrganizationId is null
        && (await ListLeavingAsync(cancellationToken)).Contains(UserId.From(campaign.OrganizerUserId));

    private async Task<IReadOnlyList<UserId>> ListLeavingAsync(CancellationToken cancellationToken) =>
        _authorization.Has(FinancialPermissions.GivingManage) ? [] : await _leaving.ListAsync(cancellationToken);

    /// <summary>
    /// Somebody raising money for themselves is named twice. A member beneficiary without an identifier was given
    /// the name of whoever opened it.
    /// </summary>
    private static bool IsForWhoeverRunsIt(Campaign campaign) =>
        campaign.BeneficiaryId == campaign.OrganizerUserId
        || (campaign.BeneficiaryType == BeneficiaryType.Member && campaign.BeneficiaryId is null);
}
