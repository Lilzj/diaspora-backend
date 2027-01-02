using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Contracts.V1.Responses;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Extensibility.Campaigns;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;

namespace Diaspora.Modules.Financial.Application.Campaigns;

/// <summary>
/// Takes no gifts for a fundraiser while whoever it belongs to is away, and shows it as paused. Every way to give asks
/// here, and so does every page that offers one.
/// <para>
/// <b>A member who waits for their account to be deleted (23 Dec 2026).</b> People gave to it, so the erasure keeps the
/// story and what was raised, and takes the member's name, the numbers to reach them on and their pictures off it. It
/// reads that way from the day they ask. A gift would hold the deletion up too: an account whose fundraiser still holds
/// money is not deleted, so one from a stranger would put it off by a week, and by another after that, until the member
/// came back to settle it.
/// </para>
/// <para>
/// <b>An organization that takes no money for now (1 Jan 2027).</b> Its fundraisers rest with it and start again with
/// it. The name, the story and the pictures are the organization's and stay. What was given stays too, and whoever runs
/// its fundraising can still settle it.
/// </para>
/// <para>
/// Everybody else reads that the fundraiser is paused, which is what it is, and never why. Whoever manages fundraisers
/// for the platform still reads all of it.
/// </para>
/// </summary>
public sealed class RestingFundraisers
{
    /// <summary>For a name that has to say something. Never that somebody is leaving.</summary>
    private const string NoName = "A member";

    /// <summary>
    /// Moves that nobody is offered while a fundraiser rests: one to start it, which is refused, and one to pause it,
    /// which would change nothing that anybody can see.
    /// </summary>
    private static readonly string[] NotForNow =
    [
        nameof(CampaignStatus.PendingReview),
        nameof(CampaignStatus.Published),
        nameof(CampaignStatus.Active),
        nameof(CampaignStatus.Paused)
    ];

    private readonly ICampaignRepository _campaigns;
    private readonly ICampaignOrganizerAuthority _organizations;
    private readonly ILeavingMembers _leaving;
    private readonly FinancialAuthorizationService _authorization;

    public RestingFundraisers(
        ICampaignRepository campaigns,
        ICampaignOrganizerAuthority organizations,
        ILeavingMembers leaving,
        FinancialAuthorizationService authorization)
    {
        _campaigns = campaigns;
        _organizations = organizations;
        _leaving = leaving;
        _authorization = authorization;
    }

    public async Task<CampaignResponse> ShowAsync(
        Campaign campaign, CampaignResponse response, CancellationToken cancellationToken) =>
        (await ShowAsync([(campaign, response)], cancellationToken))[0];

    /// <summary>The same for a page of them, with one question about all of their organizations.</summary>
    public async Task<IReadOnlyList<CampaignResponse>> ShowAsync(
        IReadOnlyList<(Campaign Campaign, CampaignResponse Response)> page, CancellationToken cancellationToken)
    {
        var closed = await ListTakingNoMoneyAsync(
            page.Select(row => row.Campaign.OrganizationId).OfType<Guid>(), cancellationToken);

        var shown = new List<CampaignResponse>(page.Count);

        foreach (var (campaign, response) in page)
        {
            if (campaign.OrganizationId is { } organization)
            {
                shown.Add(closed.Contains(organization) ? Paused(campaign, response) : response);
            }
            else
            {
                shown.Add(await IsRunByOneAsync(campaign, cancellationToken)
                    ? WithoutTheMember(campaign, Paused(campaign, response))
                    : response);
            }
        }

        return shown;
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
        (await ListRestingAsync([cause], cancellationToken)).Contains(cause.Id.Value);

    /// <summary>Those of these causes that somebody can give to.</summary>
    public async Task<IReadOnlyList<DonationCause>> ListOpenAsync(
        IReadOnlyList<DonationCause> causes, CancellationToken cancellationToken)
    {
        var resting = await ListRestingAsync(causes, cancellationToken);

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

    /// <summary>Nobody can give to it, whoever reads. Whoever manages all of them reads the state it is really in.</summary>
    private CampaignResponse Paused(Campaign campaign, CampaignResponse response) =>
        ReadsEverything
            ? response with { CanDonate = false }
            : response with
            {
                CanDonate = false,
                Status = campaign.AcceptsDonations ? nameof(CampaignStatus.Paused) : response.Status,
                AvailableTransitions = [.. response.AvailableTransitions.Except(NotForNow)]
            };

    private CampaignResponse WithoutTheMember(Campaign campaign, CampaignResponse response) =>
        ReadsEverything
            ? response
            : response with
            {
                OrganizerName = NoName,
                BeneficiaryName = campaign.RaisedForItsOrganizer ? NoName : response.BeneficiaryName,
                CoverImage = null,
                Gallery = []
            };

    private async Task<bool> IsRunByOneAsync(Campaign campaign, CancellationToken cancellationToken) =>
        campaign.OrganizationId is null
        && await _leaving.IncludesAsync(UserId.From(campaign.OrganizerUserId), cancellationToken);

    private async Task<HashSet<Guid>> ListRestingAsync(
        IReadOnlyCollection<DonationCause> causes, CancellationToken cancellationToken)
    {
        var resting = new HashSet<Guid>();
        var leaving = await _leaving.ListAsync(cancellationToken);

        if (leaving.Count > 0)
        {
            resting.UnionWith(await _campaigns.ListCausesRunByAsync(
                [.. leaving.Select(member => member.Value)], cancellationToken));
        }

        var organizations = await _campaigns.FindOrganizationsOfAsync(
            [.. causes.Select(cause => cause.Id)], cancellationToken);
        var closed = await ListTakingNoMoneyAsync(organizations.Values, cancellationToken);

        resting.UnionWith(organizations.Where(cause => closed.Contains(cause.Value)).Select(cause => cause.Key));

        return resting;
    }

    private async Task<IReadOnlySet<Guid>> ListTakingNoMoneyAsync(
        IEnumerable<Guid> organizations, CancellationToken cancellationToken)
    {
        Guid[] asked = [.. organizations.Distinct()];

        return asked.Length == 0
            ? new HashSet<Guid>()
            : await _organizations.FindTakingNoMoneyAsync(asked, cancellationToken);
    }
}
