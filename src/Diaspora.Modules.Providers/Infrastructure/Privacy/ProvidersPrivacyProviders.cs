using Diaspora.Contracts.Providers.V1;
using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Media.Integration;
using Diaspora.Modules.Providers.Application.Services;
using Diaspora.Modules.Providers.Domain.Enums;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.Modules.Providers.Domain.Reviews;
using Diaspora.Modules.Providers.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Providers.Infrastructure.Privacy;

/// <summary>
/// The module's name in a privacy receipt, and the data sets it holds about a member. A provider is called a
/// business in all of them, as the app calls it.
/// </summary>
internal static class ProvidersPrivacy
{
    public const string Module = ProvidersModuleMetadata.Name;

    public const string ReviewsDataSet = "business reviews you wrote";
    public const string RecommendationsDataSet = "business recommendations you gave";
    public const string TeamsDataSet = "business teams you belonged to";
    public const string BusinessesDataSet = "businesses only you ran";
    public const string BusinessDetailsDataSet = "your details on businesses only you ran";
    public const string BusinessesWithTeamDataSet = "businesses you own that other people help run";
    public const string BusinessesUnderReviewDataSet = "businesses under review";
    public const string RepliesDataSet = "replies you wrote to business reviews";
    public const string VerificationsDataSet = "business verifications you asked for";
    public const string OwnedBusinessesDataSet = "businesses you own";

    /// <summary>What the page of a business nobody else ran says about its closing, to whoever manages it.</summary>
    public const string BusinessClosedReason = "The only person running it deleted their account.";

    public const string BusinessesReason =
        "They are closed, and kept with any reviews other people wrote. One listed as a person rather than a "
        + "company no longer has a name, words or photos on it.";

    public const string BusinessesWithTeamReason =
        "Other people still help run them, so they stay as they are until somebody else is an owner.";

    public const string BusinessesUnderReviewReason =
        "Under review. They are closed, and your contact details cleared, when the review ends.";

    public const string RepliesReason =
        "Each one is the business's answer to a review, and stays with it.";

    public const string VerificationsReason =
        "They are part of the business's own record of what was checked, and stay with it.";
}

/// <summary>
/// Erases what a member did with businesses in the directory: wrote about them, recommended them, helped run
/// them, ran them (22 Dec 2026, PR 4b).
/// <para>
/// <b>Their reviews and recommendations go</b>, the ones they had already deleted included, and the rating is
/// counted again without them. Purged rather than removed: a business holds one row for each author and
/// deleted flag, so hiding a second one would break its unique index.
/// </para>
/// <para>
/// <b>A business only they ran is closed, never purged (Q10)</b>: other people's reviews hang off it. What says
/// how to reach them and where is cleared, with what became of its checks and what a reviewer wrote about them
/// (23 Dec 2026), and from a page listed as a person everything that says who (<see cref="Provider.ForgetOwner"/>).
/// One that was never published is archived instead: a closed business can still be opened from a link, and closing
/// a draft would publish it.
/// </para>
/// <para>
/// <b>They stay its owner</b>, under an identifier that points at the anonymised account. A provider always has
/// an owner, and everything that reads one asks who it is; the page itself names nobody. A team they only
/// belonged to, or owned with somebody else, they leave.
/// </para>
/// <para>
/// <b>Left as it is:</b> a business other people still help run, whose only owner they are. The account's
/// deletion is refused while there is one (<c>ProviderOwnershipBlockers</c>), so this is what a provider asked
/// directly answers. And one staff have suspended, which the domain will not close and whose details may be the
/// evidence (Q13).
/// </para>
/// <para>
/// <b>Until nobody has to decide about it any more (23 Dec 2026, <see cref="IErasureReviews"/>).</b> Then the details
/// go like those of any other. One that staff let stand closes; one they took down for good stays down, because the
/// page of a closed business opens from a link again.
/// </para>
/// <para>
/// <b>Kept with the member's identifier</b>, which shows as a deleted member: the replies they wrote for a business,
/// the verifications they asked for on one that is not emptied, and who invited whom to a team.
/// </para>
/// </summary>
public sealed class ProvidersDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly IMediaAttachments _media;
    private readonly ReviewSummaryService _summaries;
    private readonly IErasureReviews _staff;
    private readonly IClock _clock;

    public ProvidersDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        IMediaAttachments media,
        ReviewSummaryService summaries,
        IErasureReviews staff,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(summaries);
        ArgumentNullException.ThrowIfNull(staff);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _summaries = summaries;
        _staff = staff;
        _clock = clock;
    }

    public string Module => ProvidersPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        if (plan.EndsAnything)
        {
            await EndAsync(member, plan, cancellationToken);
        }

        if (plan.Rated.Count > 0)
        {
            await RefreshRatingsAsync(plan, cancellationToken);
        }

        if (plan.RemovesAnything)
        {
            await RemoveAsync(member, plan, cancellationToken);
        }

        return Results(plan);
    }

    /// <summary>
    /// The first phase: what they wrote is withdrawn, the teams they were on carry on without them, and what
    /// nobody else runs closes.
    /// </summary>
    private Task EndAsync(UserId member, Plan plan, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;

        return _dbContext.SaveStagedAsync(
            () =>
            {
                plan.Reviews.ForEach(review => review.Withdraw());
                plan.Recommendations.ForEach(recommendation => recommendation.Withdraw());
                plan.TeamsLeft.ForEach(provider => provider.RemoveMember(member, member));

                foreach (var provider in plan.Closing)
                {
                    if (provider.PublishedAt is null)
                    {
                        provider.Archive(now, ProvidersPrivacy.BusinessClosedReason);
                    }
                    else
                    {
                        provider.Close(now, ProvidersPrivacy.BusinessClosedReason);
                    }
                }

                return Task.CompletedTask;
            },
            cancellationToken);
    }

    /// <summary>
    /// The second phase: every rating they were part of is counted again. After a save, because it is counted
    /// from the reviews table, where a review still in the change tracker is as it was.
    /// <para>
    /// <b>And before the reviews go</b>, which it does not need them to have done: a withdrawn review is not
    /// counted. Nothing repairs a rating on a timer, so a run that stopped between the two has to find the
    /// reviews again, or the business would keep their stars for good.
    /// </para>
    /// </summary>
    private Task RefreshRatingsAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () => _summaries.RefreshManyAsync(plan.Rated, cancellationToken),
            cancellationToken);

    /// <summary>The last phase: the stored copies of their licences first, then what goes for good.</summary>
    private Task RemoveAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                // Before anything is cleared: a page that no longer names a person is not asked for its photos.
                foreach (var page in plan.Forgotten.Where(provider => provider.NamesAPerson))
                {
                    await _media.EraseForOwnerAsync(MediaOwnerType.Provider, page.Id.Value, cancellationToken);
                }

                // A licence keeps the identifier it was sent, and nothing checked whose file it names.
                await _media.EraseUploadedByAsync(member.Value, plan.LicenceFiles, cancellationToken);

                _purge.PurgeRange(plan.Reviews);
                _purge.PurgeRange(plan.Recommendations);

                plan.Forgotten.ForEach(provider => provider.ForgetOwner(member));
            },
            cancellationToken);

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var reviews = await Read<ProviderReview>(tracking)
            .Where(review => review.ReviewerId == member)
            .ToListAsync(cancellationToken);

        var recommendations = await Read<ProviderRecommendation>(tracking)
            .Where(recommendation => recommendation.RecommenderId == member)
            .ToListAsync(cancellationToken);

        var ratedIds = reviews.Select(review => review.ProviderId)
            .Concat(recommendations.Select(recommendation => recommendation.ProviderId))
            .Distinct()
            .ToList();

        // Every provider in one read, so that one they both ran and once reviewed is one object. Split,
        // because each brings a dozen owned collections with it.
        var providers = await Read<Provider>(tracking)
            .AsSplitQuery()
            .Where(provider => ratedIds.Contains(provider.Id) || provider.Members.Any(row => row.UserId == member))
            .ToListAsync(cancellationToken);

        var onlyOwner = providers
            .Where(provider => provider.RoleOf(member) == ProviderRole.Owner
                               && !provider.Members.Any(row => row.Role == ProviderRole.Owner && row.UserId != member))
            .ToList();

        // Closed, archived or deleted, it has nothing left for the rest of the team to run.
        var withTeam = onlyOwner
            .Where(provider => provider.Members.Count > 1
                               && !provider.IsDeleted
                               && provider.Status is not (ProviderStatus.Closed or ProviderStatus.Archived))
            .ToList();

        // What staff still have to decide about, and not what other members wrote about it, as "reviews" means here.
        var waiting = await _staff.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Provider,
            onlyOwner.Except(withTeam)
                .Where(provider => provider.Status == ProviderStatus.Suspended)
                .Select(provider => provider.Id.Value)
                .ToList(),
            cancellationToken);

        var theirs = onlyOwner.Except(withTeam).Where(provider => !waiting.Contains(provider.Id.Value)).ToList();
        var forgotten = theirs.Where(provider => provider.HoldsDetailsOf(member)).ToList();
        var emptied = forgotten.Select(provider => provider.Id).ToList();

        return new Plan
        {
            Reviews = reviews,
            Recommendations = recommendations,
            Rated = providers.Where(provider => ratedIds.Contains(provider.Id)).ToList(),
            TeamsLeft = providers.Where(provider => provider.RoleOf(member) is not null).Except(onlyOwner).ToList(),
            Businesses = theirs.Count,

            // One that is suspended with nobody left to decide was taken down for good, and stays down.
            Closing = theirs
                .Where(provider => !provider.IsDeleted
                                   && provider.Status is not (ProviderStatus.Closed
                                       or ProviderStatus.Archived
                                       or ProviderStatus.Suspended))
                .ToList(),
            Forgotten = forgotten,
            LicenceFiles = forgotten
                .SelectMany(provider => provider.Certifications)
                .Select(certification => certification.EvidenceMediaId?.Value)
                .OfType<Guid>()
                .ToList(),
            WithTeam = withTeam.Count,
            UnderReview = waiting.Count,

            // A reply to a review of their own goes with it.
            Replies = await _dbContext.Set<ProviderReview>().IgnoreQueryFilters().AsNoTracking()
                .CountAsync(review => review.RespondedBy == member && review.ReviewerId != member, cancellationToken),
            Verifications = await _dbContext.Set<Provider>().IgnoreQueryFilters().AsNoTracking()
                .Where(provider => !emptied.Contains(provider.Id))
                .SelectMany(provider => provider.Verifications)
                .CountAsync(verification => verification.SubmittedBy == member, cancellationToken)
        };
    }

    /// <summary>Every row of one kind, deleted ones included.</summary>
    private IQueryable<T> Read<T>(bool tracking)
        where T : class
    {
        var rows = _dbContext.Set<T>().IgnoreQueryFilters();

        return tracking ? rows : rows.AsNoTracking();
    }

    // ── The receipt ──────────────────────────────────────────────────────────────────────────

    private static IReadOnlyList<ErasureResult> Results(Plan plan) =>
    [
        Deleted(ProvidersPrivacy.ReviewsDataSet, plan.Reviews.Count),
        Deleted(ProvidersPrivacy.RecommendationsDataSet, plan.Recommendations.Count),
        Deleted(ProvidersPrivacy.TeamsDataSet, plan.TeamsLeft.Count),
        Retained(ProvidersPrivacy.BusinessesDataSet, plan.Businesses, ProvidersPrivacy.BusinessesReason),
        Anonymized(ProvidersPrivacy.BusinessDetailsDataSet, plan.Forgotten.Count),
        Retained(
            ProvidersPrivacy.BusinessesWithTeamDataSet, plan.WithTeam, ProvidersPrivacy.BusinessesWithTeamReason),
        KeptUntil.ReviewEnds(
            ProvidersPrivacy.Module,
            ProvidersPrivacy.BusinessesUnderReviewDataSet,
            plan.UnderReview,
            ProvidersPrivacy.BusinessesUnderReviewReason),
        Retained(ProvidersPrivacy.RepliesDataSet, plan.Replies, ProvidersPrivacy.RepliesReason),
        Retained(ProvidersPrivacy.VerificationsDataSet, plan.Verifications, ProvidersPrivacy.VerificationsReason),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(ProvidersPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(ProvidersPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept under the member's identifier, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(ProvidersPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(ProvidersPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<ProviderReview> Reviews { get; init; }

        public required List<ProviderRecommendation> Recommendations { get; init; }

        /// <summary>The businesses whose rating or recommendation count the member is in.</summary>
        public required List<Provider> Rated { get; init; }

        public required List<Provider> TeamsLeft { get; init; }

        /// <summary>Those nobody else runs, closed by this run or before it.</summary>
        public required int Businesses { get; init; }

        public required List<Provider> Closing { get; init; }

        public required List<Provider> Forgotten { get; init; }

        public required List<Guid> LicenceFiles { get; init; }

        public required int WithTeam { get; init; }

        public required int UnderReview { get; init; }

        public required int Replies { get; init; }

        public required int Verifications { get; init; }

        public bool EndsAnything =>
            Reviews.Count + Recommendations.Count + TeamsLeft.Count + Closing.Count > 0;

        public bool RemovesAnything => Reviews.Count + Recommendations.Count + Forgotten.Count > 0;
    }
}

/// <summary>
/// Gives a member back what they wrote about businesses in the directory, and what they told it about their own
/// (22 Dec 2026, PR 4b).
/// <para>
/// The whole of a business they own; of one they only help run, their place on its team. No other person's
/// name or identifier: a reply they wrote says which business it was for, and not whose review it answered.
/// </para>
/// </summary>
public sealed class ProvidersDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public ProvidersDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => ProvidersPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var reviews = await _dbContext.Set<ProviderReview>().IgnoreQueryFilters().AsNoTracking()
            .Where(review => review.ReviewerId == member)
            .OrderBy(review => review.CreatedAt)
            .ToListAsync(cancellationToken);

        var recommendations = await _dbContext.Set<ProviderRecommendation>().IgnoreQueryFilters().AsNoTracking()
            .Where(recommendation => recommendation.RecommenderId == member)
            .OrderBy(recommendation => recommendation.CreatedAt)
            .ToListAsync(cancellationToken);

        var replied = await _dbContext.Set<ProviderReview>().IgnoreQueryFilters().AsNoTracking()
            .Where(review => review.RespondedBy == member)
            .OrderBy(review => review.RespondedAt)
            .ToListAsync(cancellationToken);

        var named = reviews.Select(review => review.ProviderId)
            .Concat(recommendations.Select(recommendation => recommendation.ProviderId))
            .Concat(replied.Select(review => review.ProviderId))
            .Distinct()
            .ToList();

        var providers = await _dbContext.Set<Provider>().IgnoreQueryFilters().AsNoTracking()
            .AsSplitQuery()
            .Where(provider => named.Contains(provider.Id)
                               || provider.Members.Any(row => row.UserId == member)
                               || provider.Verifications.Any(row => row.SubmittedBy == member))
            .OrderBy(provider => provider.CreatedAt)
            .ToListAsync(cancellationToken);

        var names = providers.ToDictionary(provider => provider.Id, provider => provider.Name.Value);

        return
        [
            Section(ProvidersPrivacy.ReviewsDataSet, reviews.Select(review => Review(review, names))),
            Section(
                ProvidersPrivacy.RecommendationsDataSet,
                recommendations.Select(recommendation => Recommendation(recommendation, names))),
            Section(
                ProvidersPrivacy.RepliesDataSet,
                replied.Select(review => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["business"] = names.GetValueOrDefault(review.ProviderId),
                    ["reply"] = review.Response,
                    ["repliedAt"] = review.RespondedAt,
                })),
            Section(
                ProvidersPrivacy.TeamsDataSet,
                providers.SelectMany(provider => provider.Members
                    .Where(row => row.UserId == member)
                    .Select(row => Membership(provider, row)))),
            Section(
                ProvidersPrivacy.OwnedBusinessesDataSet,
                providers.Where(provider => provider.RoleOf(member) == ProviderRole.Owner).Select(Business)),
            Section(
                ProvidersPrivacy.VerificationsDataSet,
                providers.SelectMany(provider => provider.Verifications
                    .Where(row => row.SubmittedBy == member)
                    .Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["business"] = provider.Name.Value,
                        ["kind"] = row.Kind.ToString(),
                        ["state"] = row.State.ToString(),
                        ["reason"] = row.Reason,
                        ["submittedAt"] = row.SubmittedAt,
                        ["decidedAt"] = row.DecidedAt,
                        ["expiresAt"] = row.ExpiresAt,
                    }))),
        ];
    }

    private static Dictionary<string, object?> Review(
        ProviderReview review, Dictionary<ProviderId, string> names) =>
        new(StringComparer.Ordinal)
        {
            ["business"] = names.GetValueOrDefault(review.ProviderId),
            ["rating"] = review.Rating,
            ["title"] = review.Title,
            ["body"] = review.Body,
            ["status"] = review.Status.ToString(),
            ["writtenAt"] = review.CreatedAt,
            ["editedAt"] = review.EditedAt,
            ["deletedAt"] = review.DeletedAt,
            ["businessReply"] = review.Response,
            ["businessRepliedAt"] = review.RespondedAt,
        };

    private static Dictionary<string, object?> Recommendation(
        ProviderRecommendation recommendation, Dictionary<ProviderId, string> names) =>
        new(StringComparer.Ordinal)
        {
            ["business"] = names.GetValueOrDefault(recommendation.ProviderId),
            ["kind"] = recommendation.Kind.ToString(),
            ["note"] = recommendation.Note,
            ["skill"] = recommendation.Skill,
            ["isWithdrawn"] = recommendation.IsWithdrawn,
            ["givenAt"] = recommendation.CreatedAt,
            ["deletedAt"] = recommendation.DeletedAt,
        };

    private static Dictionary<string, object?> Membership(Provider provider, ProviderMembership membership) =>
        new(StringComparer.Ordinal)
        {
            ["businessId"] = provider.Id.Value,
            ["business"] = provider.Name.Value,
            ["role"] = membership.Role.ToString(),
            ["title"] = membership.Title,
            ["isPubliclyListed"] = membership.IsPubliclyListed,
            ["joinedAt"] = membership.JoinedAt,
        };

    private static Dictionary<string, object?> Business(Provider provider) =>
        new(StringComparer.Ordinal)
        {
            ["businessId"] = provider.Id.Value,
            ["name"] = provider.Name.Value,
            ["link"] = provider.Slug.Value,
            ["type"] = provider.Type.ToString(),
            ["status"] = provider.Status.ToString(),
            ["statusReason"] = provider.StatusReason,
            ["description"] = provider.Profile.Description.Body,
            ["tagline"] = provider.Profile.Tagline,
            ["mission"] = provider.Profile.Mission,
            ["foundedOn"] = provider.Profile.FoundedOn,
            ["tags"] = provider.Tags.Select(tag => tag.Label).ToList(),
            ["languages"] = provider.Languages.Select(language => language.Code).ToList(),
            ["location"] = Place(provider.Location),
            ["branches"] = provider.Locations
                .Select(branch => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = branch.Name,
                    ["location"] = Place(branch.Place),
                    ["phone"] = branch.PhoneNumber,
                    ["openingHoursNote"] = branch.OperatingHoursNote,
                })
                .ToList(),
            ["contactMethods"] = provider.ContactMethods
                .Select(method => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = method.Kind.ToString(),
                    ["value"] = method.Value,
                    ["label"] = method.Label,
                    ["isPublic"] = method.IsPublic,
                })
                .ToList(),
            ["registration"] = provider.Organization is { } organization ? Registration(organization) : null,
            ["licences"] = provider.Certifications
                .Select(certification => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = certification.Name,
                    ["issuer"] = certification.Issuer,
                    ["reference"] = certification.Reference,
                    ["issuedOn"] = certification.IssuedOn,
                    ["expiresOn"] = certification.ExpiresOn,
                })
                .ToList(),
            ["services"] = provider.Services
                .Select(service => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["name"] = service.Name,
                    ["description"] = service.Description,
                    ["priceFrom"] = service.Pricing.MinAmount,
                    ["priceTo"] = service.Pricing.MaxAmount,
                    ["currency"] = service.Pricing.Currency,
                })
                .ToList(),

            // Every check, whoever on the team asked for it: an erasure clears them all, and the API gives whoever
            // manages the business the same. Without the code beside the sentence, which is for staff.
            ["verifications"] = provider.Verifications
                .Select(claim => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["kind"] = claim.Kind.ToString(),
                    ["state"] = claim.State.ToString(),
                    ["reason"] = claim.Reason,
                    ["submittedAt"] = claim.SubmittedAt,
                    ["decidedAt"] = claim.DecidedAt,
                    ["expiresAt"] = claim.ExpiresAt,
                })
                .ToList(),
            ["averageRating"] = provider.ReviewSummary.HasReviews ? provider.ReviewSummary.Average : null,
            ["createdAt"] = provider.CreatedAt,
            ["publishedAt"] = provider.PublishedAt,
            ["deletedAt"] = provider.DeletedAt,
        };

    private static Dictionary<string, object?> Place(ProviderLocationContext place) =>
        new(StringComparer.Ordinal)
        {
            ["address"] = place.AddressLine,
            ["postalCode"] = place.PostalCode,
            ["area"] = place.AreaName,
            ["city"] = place.CityName,
            ["country"] = place.CountryCode,
            ["latitude"] = place.Latitude,
            ["longitude"] = place.Longitude,
        };

    private static Dictionary<string, object?> Registration(ProviderOrganization organization) =>
        new(StringComparer.Ordinal)
        {
            ["legalName"] = organization.LegalName,
            ["registrationNumber"] = organization.RegistrationNumber,
            ["jurisdiction"] = organization.RegistrationJurisdiction,
            ["registeredOn"] = organization.RegisteredOn,
            ["taxIdentifier"] = organization.TaxIdentifier,
        };

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(ProvidersPrivacy.Module, dataSet, [.. records]);
}
