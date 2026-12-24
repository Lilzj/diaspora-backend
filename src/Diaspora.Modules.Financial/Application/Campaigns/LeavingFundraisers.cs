using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// Shows a fundraiser without the member who runs it, and takes no gifts for it, while they wait for their account
/// to be deleted (23 Dec 2026).
/// <para>
/// People gave to it, so the erasure keeps the story and what was raised, and takes the member's name, the numbers
/// to reach them on and their pictures off it. It reads that way from the day they ask. One run for an
/// organisation is the organisation's, and so is the name on it.
/// </para>
/// <para>
/// <b>A gift would hold the deletion up.</b> An account whose fundraiser still holds money is not deleted, so one
/// from a stranger would put it off by a week, and by another after that, until the member came back to settle it.
/// Everybody else reads that the fundraiser is paused, which is what it is, and never why.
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
        Campaign campaign, CampaignResponse response, CancellationToken cancellationToken)
    {
        if (!await IsRunByOneAsync(campaign, cancellationToken))
        {
            return response;
        }

        // Nobody can give to it, whoever reads.
        var resting = response with { CanDonate = false };

        return ReadsEverything
            ? resting
            : resting with
            {
                Status = campaign.AcceptsDonations ? nameof(CampaignStatus.Paused) : response.Status,
                OrganizerName = NoName,
                BeneficiaryName = campaign.RaisedForItsOrganizer ? NoName : response.BeneficiaryName,
                CoverImage = null,
                Gallery = []
            };
    }

    public async Task<IReadOnlyList<CampaignUpdateResponse>> ShowAsync(
        Campaign campaign, IReadOnlyList<CampaignUpdateResponse> updates, CancellationToken cancellationToken) =>
        await HidesPicturesAsync(campaign, cancellationToken)
            ? [.. updates.Select(update => update with { AuthorName = NoName, MediaReferences = [] })]
            : updates;

    /// <summary>
    /// Whether whoever is asking reads the fundraiser and its updates without their pictures. The files answer the same
    /// (<see cref="FundraiserAudience"/>), or a picture that is off the page would still open for whoever has its
    /// address.
    /// </summary>
    public async Task<bool> HidesPicturesAsync(Campaign campaign, CancellationToken cancellationToken) =>
        !ReadsEverything && await IsRunByOneAsync(campaign, cancellationToken);

    /// <summary>
    /// Whether a cause takes no gifts for now. Each fundraiser opened one when it was published, and that is what
    /// people give to.
    /// </summary>
    public async Task<bool> RestsAsync(DonationCause cause, CancellationToken cancellationToken) =>
        (await ListRestingAsync(cancellationToken)).Contains(cause.Id.Value);

    /// <summary>Those of these causes that somebody can give to.</summary>
    public async Task<IReadOnlyList<DonationCause>> ListOpenAsync(
        IReadOnlyList<DonationCause> causes, CancellationToken cancellationToken)
    {
        var resting = await ListRestingAsync(cancellationToken);

        return resting.Count == 0 ? causes : [.. causes.Where(cause => !resting.Contains(cause.Id.Value))];
    }

    /// <summary>What somebody wrote with a gift goes with their account. The gift is the fundraiser's record.</summary>
    public async Task<IReadOnlyList<CampaignSupporterResponse>> ShowAsync(
        IReadOnlyList<CampaignSupporterResponse> supporters, CancellationToken cancellationToken)
    {
        IReadOnlyList<UserId> leaving = ReadsEverything ? [] : await _leaving.ListAsync(cancellationToken);

        return leaving.Count == 0
            ? supporters
            :
            [
                .. supporters.Select(supporter => leaving.Any(member => member.Value == supporter.UserId)
                    ? supporter with { Message = null }
                    : supporter)
            ];
    }

    private bool ReadsEverything => _authorization.Has(FinancialPermissions.GivingManage);

    private async Task<bool> IsRunByOneAsync(Campaign campaign, CancellationToken cancellationToken) =>
        campaign.OrganizationId is null
        && await _leaving.IncludesAsync(UserId.From(campaign.OrganizerUserId), cancellationToken);

    private async Task<IReadOnlySet<Guid>> ListRestingAsync(CancellationToken cancellationToken)
    {
        var leaving = await _leaving.ListAsync(cancellationToken);

        return leaving.Count == 0
            ? new HashSet<Guid>()
            : await _campaigns.ListCausesRunByAsync(
                [.. leaving.Select(member => member.Value)], cancellationToken);
    }
}
