using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Housing.Application.Services;
using Diaspora.Modules.Housing.Domain.Analytics;
using Diaspora.Modules.Housing.Domain.Enums;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Housing.Domain.Neighborhoods;
using Diaspora.Modules.Housing.Domain.Reports;
using Diaspora.Modules.Housing.Domain.Reservations;
using Diaspora.Modules.Housing.Domain.Reviews;
using Diaspora.Modules.Housing.Domain.ValueObjects;
using Diaspora.Modules.Housing.Domain.Viewings;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Housing.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class HousingPrivacy
{
    public const string Module = HousingModuleMetadata.Name;

    // As somebody looking for a home.
    public const string ViewingsAskedDataSet = "viewings you asked for";
    public const string RequestsMadeDataSet = "requests you made for a home";
    public const string TenanciesDataSet = "homes you signed for or lived in";
    public const string TenancyWordsDataSet = "what you wrote about the homes you signed for or lived in";
    public const string ReviewsDataSet = "reviews you wrote about landlords";

    // About neighbourhoods.
    public const string InsightsDataSet = "what you wrote about neighbourhoods";
    public const string EndorsementsDataSet = "what other people wrote about neighbourhoods that you agreed with";

    // As a landlord.
    public const string HomesDataSet = "homes nobody else asked about";
    public const string HomesKeptDataSet = "homes other people viewed, asked for or reviewed";
    public const string HomesLivedInDataSet = "homes another member lives in or signed for";
    public const string FiguresDataSet = "figures of your homes";
    public const string LandlordDataSet = "your landlord profile";
    public const string LandlordDetailsDataSet = "your details on that profile and those homes, and what you wrote to people who asked about them";
    public const string RepliesDataSet = "your replies to reviews";
    public const string UnderReviewDataSet = "homes and a landlord profile under review";

    public const string ReportsDataSet = "home reports you filed";
    public const string ModerationNotesDataSet = "moderation notes you wrote about homes";

    // In the export only.
    public const string LandlordDataSetExported = "landlord profile";
    public const string HomesDataSetExported = "your homes";
    public const string ViewingsReceivedDataSet = "viewings of your homes";
    public const string RequestsReceivedDataSet = "requests for your homes";
    public const string MeetingPlacesWithheldDataSet = "where you were asked to meet";
    public const string ModerationNotesWithheldDataSet = "moderation notes on your homes";
    public const string ModerationStateWithheldDataSet = "report counts and moderation state of your homes";
    public const string ReportDecisionsWithheldDataSet = "moderators' notes on the reports you filed";

    /// <summary>What a seeker reads on their viewing, their request and the home itself, once its landlord has gone.</summary>
    public const string LandlordClosedReason = HousingListing.ForgottenDescription;

    public const string TenanciesReason =
        "A tenancy is the landlord's record of who their home was let to as well. It shows you as a deleted member.";

    public const string HomesKeptReason =
        "They are closed, and the people waiting for an answer are told. They stay, with a title and a rent and nothing "
        + "else of yours, so that everybody who dealt with you can still see what for. The address is gone from them.";

    public const string HomesLivedInReason =
        "Another member's tenancy depends on them. They are closed, with a title and a rent and nothing else of yours. "
        + "The address is gone from them.";

    public const string LandlordReason =
        "It is closed, and nobody can open it. It stays because other people's viewings, tenancies and reviews may "
        + "point to it. One that was a person rather than a business no longer has a name on it.";

    /// <summary>
    /// It says what goes and not that all of it does: a home that somebody else dealt with, and the profile, stay when
    /// the review has ended, closed and emptied like the others.
    /// </summary>
    public const string UnderReviewReason =
        "Closed to everybody looking for a home, and under review. Your details on them are deleted when the review ends.";

    public const string ReportsReason =
        "Kept word for word, for whoever is responsible for what you reported. They no longer say that it was you.";

    public const string ModerationNotesReason =
        "Notes written as staff belong to the record of what they are about, and stay with it.";

    public const string MeetingPlacesWithheldReason =
        "The landlord wrote them, and one may be where somebody lives.";

    public const string ModerationNotesWithheldReason = "Moderators' notes are the safety team's private record.";

    public const string ModerationStateWithheldReason =
        "How often something was reported, and whether it is held for review, is the safety team's record.";
}

/// <summary>
/// Erases what a member did in Housing, on both sides of it: looked for a home, and let one (22 Dec 2026, PR 5b).
/// <para>
/// <b>What somebody else is waiting on ends first</b>, through the domain, so that they hear it from the platform: an
/// open viewing is called off and an open request cancelled with its units put back, whichever side of it the member
/// was on. <b>A tenancy agreement two people signed is not ended.</b> One of them leaving the platform does not end it.
/// </para>
/// <para>
/// <b>As a seeker, everything goes but a tenancy they signed or lived in.</b> That one is the landlord's record of who
/// their home was let to, and stays without the words the member wrote on it. A review they wrote goes, and the
/// landlord's rating is counted again without it. So does what they wrote about a neighbourhood, with everybody's
/// agreement to it; and their own agreement to what others wrote, each counted again without them.
/// </para>
/// <para>
/// <b>A home somebody else viewed, asked for, lived in or reviewed stays, archived.</b> Their own record holds no copy
/// of its title, so without it their list would name nothing. It keeps its title, its rent, what kind of home it was
/// and the country, which a home cannot be without; <b>the exact address and the point on the map go</b>, with the
/// town, the words, the pictures and the figures, which say which neighbourhood it was in. A home nobody else dealt
/// with is purged, with its photographs and figures.
/// </para>
/// <para>
/// <b>The landlord profile stays, closed and emptied</b>, because tenancies and reviews point at it. The reviews are
/// their authors' and stay; the replies were the member's and go. A person's name goes; a business keeps its own.
/// </para>
/// <para>
/// <b>Left as it is:</b> a home a moderator has taken down for review, and whoever lets it, beyond closing them (Q13).
/// One a moderator has suspended for good is erased like any other, and so is one that nobody still has to decide
/// about when the erasure is run again (<see cref="IErasureReviews"/>, 23 Dec 2026). <b>Reports they filed</b> stay
/// word for word and no longer say whose they are: one member may report a home once, and a unique index says so.
/// </para>
/// <para>
/// <b>When nobody can complain any more</b> (<see cref="IErasureContext.IsComplaintsPeriodOver"/>, 23 Dec 2026) the
/// reports about their homes go, and so does what moderators wrote about the ones that stay.
/// </para>
/// <para>
/// A logo is held by the landlord's page (23 Dec 2026), and Media's own erasure takes it as it takes a profile picture.
/// It is not erased by the identifier written here, which used to be whatever the app sent.
/// </para>
/// </summary>
public sealed class HousingDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly HousingMediaClaimer _media;
    private readonly IAuditStampScrubber _stamps;
    private readonly IErasureReviews _reviews;
    private readonly IErasureContext _erasure;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public HousingDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        HousingMediaClaimer media,
        IAuditStampScrubber stamps,
        IErasureReviews reviews,
        IErasureContext erasure,
        IGuidGenerator guids,
        IClock clock)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(purge);
        ArgumentNullException.ThrowIfNull(media);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(erasure);
        ArgumentNullException.ThrowIfNull(guids);
        ArgumentNullException.ThrowIfNull(clock);

        _dbContext = dbContext;
        _purge = purge;
        _media = media;
        _stamps = stamps;
        _reviews = reviews;
        _erasure = erasure;
        _guids = guids;
        _clock = clock;
    }

    public string Module => HousingPrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        // Before anything goes: what each message has to say is read from the rows as they are, and a neighbourhood
        // counts its homes again from where each one was.
        await EndAsync(member, plan, cancellationToken);
        await RemoveAsync(member, plan, cancellationToken);

        // Whether or not a report was found: a run that stopped in between has already cut the link that finds it.
        await _stamps.ScrubAsync<HousingReport>(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>
    /// The first phase: everything somebody else is waiting on comes to an end, and nothing of theirs is to let any
    /// more.
    /// </summary>
    private Task EndAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                EndTheirSearch(member, plan.Seeking, now);
                CloseTheirLetting(plan.Letting, now);

                plan.Reports.ForEach(report => report.ForgetReporter());

                return Task.CompletedTask;
            },
            cancellationToken);

    private void EndTheirSearch(UserId member, Seeking seeking, DateTimeOffset now)
    {
        foreach (var viewing in seeking.Viewings.Where(viewing => viewing.IsOpen))
        {
            viewing.Cancel(member, reason: null, now, _guids.NewSequentialGuid());
        }

        foreach (var request in seeking.Requests.Where(IsWaiting))
        {
            request.Cancel(member, reason: null, now, _guids.NewSequentialGuid());
        }
    }

    private void CloseTheirLetting(Letting letting, DateTimeOffset now)
    {
        foreach (var viewing in letting.Viewings.Where(viewing => viewing.IsOpen))
        {
            viewing.EndWithLandlord(HousingPrivacy.LandlordClosedReason, now, _guids.NewSequentialGuid());
        }

        foreach (var request in letting.Requests.Where(IsWaiting))
        {
            request.EndWithLandlord(HousingPrivacy.LandlordClosedReason, now, _guids.NewSequentialGuid());
        }

        letting.Closing.ForEach(home => home.Archive(now, changedBy: null, HousingPrivacy.LandlordClosedReason));
        letting.LandlordsClosing.ForEach(landlord => landlord.Close(now));
    }

    /// <summary>Asked for or agreed, and not signed. See the class summary for why a signed one is left.</summary>
    private static bool IsWaiting(HousingReservation request) =>
        request.HoldsUnits && request.Status != HousingReservationStatus.LeaseSigned;

    /// <summary>
    /// The second phase: the stored photographs first, then what goes for good, and what says who they were from
    /// what stays.
    /// </summary>
    private Task RemoveAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var home in plan.Letting.Removed.Concat(plan.Letting.ToForget))
                {
                    await _media.EraseAsync(home.Id.Value, cancellationToken);
                }

                await RemoveTheirSearchAsync(member, plan.Seeking, cancellationToken);
                await RemoveTheirInsightsAsync(member, plan.Insights, cancellationToken);
                RemoveTheirLetting(member, plan.Letting);
            },
            cancellationToken);

    private async Task RemoveTheirSearchAsync(UserId member, Seeking seeking, CancellationToken cancellationToken)
    {
        // In the save that takes the reviews, so that a run which stops before it still finds them: nothing counts
        // a rating again on a timer, and a landlord would keep the stars for good.
        var others = await RatingsWithoutAsync(member, seeking.Rated, cancellationToken);
        seeking.Rated.ForEach(
            landlord => landlord.ApplyReviewSummary(LandlordReviewSummary.FromRatings(others[landlord.Id])));

        _dbContext.Set<LandlordReview>().RemoveRange(seeking.Reviews);

        _purge.PurgeRange(seeking.Viewings);
        _purge.PurgeRange(seeking.RequestsRemoved);

        seeking.TenanciesToForget.ForEach(tenancy => tenancy.ForgetWordsOf(member));
    }

    /// <summary>What everybody else gave each landlord. From the reviews, and never from the rating as it stands.</summary>
    private async Task<ILookup<LandlordProfileId, int>> RatingsWithoutAsync(
        UserId member, List<LandlordProfile> landlords, CancellationToken cancellationToken)
    {
        var ids = landlords.Select(landlord => landlord.Id).ToList();

        var ratings = await Read<LandlordReview>(tracking: false)
            .Where(review => ids.Contains(review.LandlordId)
                             && review.ReviewerId != member
                             && review.Status == LandlordReviewStatus.Published)
            .Select(review => new { review.LandlordId, review.Rating })
            .ToListAsync(cancellationToken);

        return ratings.ToLookup(row => row.LandlordId, row => row.Rating);
    }

    /// <summary>
    /// Their insights and everybody's agreement to them, then their own agreement to other people's. Both leave a
    /// count behind that is kept rather than asked for, and nothing would ever put either right.
    /// </summary>
    private async Task RemoveTheirInsightsAsync(UserId member, Insights insights, CancellationToken cancellationToken)
    {
        var published = await PublishedWithoutAsync(member, insights.Neighbourhoods, cancellationToken);
        insights.Neighbourhoods.ForEach(area => area.SetApprovedInsightCount(published[area.AreaId].Count()));

        var agreed = await AgreementWithoutAsync(member, insights.AgreedWith, cancellationToken);
        insights.AgreedWith.ForEach(insight => insight.RecountEndorsements(agreed[insight.Id].Count()));

        _dbContext.Set<NeighborhoodInsightEndorsement>().RemoveRange(insights.Endorsements);
        _dbContext.Set<NeighborhoodInsightEndorsement>().RemoveRange(insights.EndorsementsOfWritten);
        _purge.PurgeRange(insights.Written);
    }

    /// <summary>What everybody else has published about each neighbourhood.</summary>
    private async Task<ILookup<Guid, NeighborhoodInsightId>> PublishedWithoutAsync(
        UserId member, List<NeighborhoodProfile> neighbourhoods, CancellationToken cancellationToken)
    {
        var areas = neighbourhoods.Select(area => (Guid?)area.AreaId).ToList();

        var insights = await Read<NeighborhoodInsight>(tracking: false)
            .Where(insight => areas.Contains(insight.AreaId)
                              && insight.AuthorId != member
                              && insight.Status == NeighborhoodInsightStatus.Approved
                              && !insight.IsDeleted)
            .Select(insight => new { insight.AreaId, insight.Id })
            .ToListAsync(cancellationToken);

        return insights.ToLookup(row => row.AreaId.GetValueOrDefault(), row => row.Id);
    }

    /// <summary>Who else agrees with each insight.</summary>
    private async Task<ILookup<NeighborhoodInsightId, Guid>> AgreementWithoutAsync(
        UserId member, List<NeighborhoodInsight> insights, CancellationToken cancellationToken)
    {
        var ids = insights.Select(insight => insight.Id).ToList();

        var endorsements = await Read<NeighborhoodInsightEndorsement>(tracking: false)
            .Where(endorsement => ids.Contains(endorsement.InsightId) && endorsement.MemberId != member)
            .Select(endorsement => new { endorsement.InsightId, endorsement.Id })
            .ToListAsync(cancellationToken);

        return endorsements.ToLookup(row => row.InsightId, row => row.Id);
    }

    private void RemoveTheirLetting(UserId member, Letting letting)
    {
        var now = _clock.UtcNow;

        // What else on the platform points at a home lets go of it when it hears that it was deleted, the advertising
        // paid for it included, and a purge says nothing. Those the member deleted themselves have said so already.
        letting.Removed
            .Where(home => !home.IsDeleted)
            .ToList()
            .ForEach(home => home.MarkDeleted(now, userId: null));

        _purge.PurgeRange(letting.Removed);
        _dbContext.Set<HousingAnalytics>().RemoveRange(letting.Figures);
        _dbContext.Set<HousingReport>().RemoveRange(letting.ReportsAbout);
        _dbContext.RemoveRange(letting.NotesAbout);

        letting.ViewingsToForget.ForEach(viewing => viewing.ForgetLandlord(member));
        letting.RequestsToForget.ForEach(request => request.ForgetWordsOf(member));
        letting.RepliesToForget.ForEach(review => review.ForgetResponse());
        letting.ToForget.ForEach(home => home.ForgetLandlord());
        letting.LandlordsToForget.ForEach(landlord => landlord.ForgetOwner(MemberProfile.ErasedDisplayName));
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken) =>
        new()
        {
            Seeking = await PlanSeekingAsync(member, tracking, cancellationToken),
            Insights = await PlanInsightsAsync(member, tracking, cancellationToken),
            Letting = await PlanLettingAsync(member, tracking, cancellationToken),
            Reports = await Read<HousingReport>(tracking)
                .Where(report => report.ReportedBy == member)
                .ToListAsync(cancellationToken),
            ModerationNotes = await Read<HousingListing>(tracking: false)
                .SelectMany(home => home.ModerationNotes)
                .CountAsync(note => note.AuthorId == member, cancellationToken)
        };

    private async Task<Seeking> PlanSeekingAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var requests = await Read<HousingReservation>(tracking)
            .AsSplitQuery()
            .Where(request => request.SeekerUserId == member)
            .ToListAsync(cancellationToken);

        var reviews = await Read<LandlordReview>(tracking)
            .Where(review => review.ReviewerId == member)
            .ToListAsync(cancellationToken);

        var tenancies = requests.Where(IsTenancy).ToList();
        var ratedIds = reviews.Select(review => review.LandlordId).Distinct().ToList();

        return new Seeking
        {
            Viewings = await Read<HousingViewing>(tracking)
                .AsSplitQuery()
                .Where(viewing => viewing.SeekerUserId == member)
                .ToListAsync(cancellationToken),
            Requests = requests,
            RequestsRemoved = requests.Except(tenancies).ToList(),
            Tenancies = tenancies.Count,
            TenanciesToForget = tenancies.Where(tenancy => tenancy.HoldsWordsOf(member)).ToList(),
            Reviews = reviews,

            // Read to settle their ratings, which a preview does not do.
            Rated = tracking && ratedIds.Count > 0
                ? await Read<LandlordProfile>(tracking: true)
                    .Where(landlord => ratedIds.Contains(landlord.Id))
                    .ToListAsync(cancellationToken)
                : []
        };
    }

    private static bool IsTenancy(HousingReservation request) =>
        request.Status is HousingReservationStatus.LeaseSigned or HousingReservationStatus.Occupied;

    private async Task<Insights> PlanInsightsAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var written = await Read<NeighborhoodInsight>(tracking)
            .Where(insight => insight.AuthorId == member)
            .ToListAsync(cancellationToken);

        var endorsements = await Read<NeighborhoodInsightEndorsement>(tracking)
            .Where(endorsement => endorsement.MemberId == member)
            .ToListAsync(cancellationToken);

        var writtenIds = written.Select(insight => insight.Id).ToList();
        var agreedIds = endorsements.Select(endorsement => endorsement.InsightId).Except(writtenIds).ToList();
        var profileIds = written
            .Where(insight => insight.IsPublished)
            .Select(insight => insight.ProfileId)
            .OfType<NeighborhoodProfileId>()
            .Distinct()
            .ToList();

        return new Insights
        {
            Written = written,
            EndorsementsOfWritten = await Read<NeighborhoodInsightEndorsement>(tracking)
                .Where(endorsement => writtenIds.Contains(endorsement.InsightId) && endorsement.MemberId != member)
                .ToListAsync(cancellationToken),
            Endorsements = endorsements,

            // Read to settle their counts, which a preview does not do.
            AgreedWith = tracking && agreedIds.Count > 0
                ? await Read<NeighborhoodInsight>(tracking: true)
                    .Where(insight => agreedIds.Contains(insight.Id))
                    .ToListAsync(cancellationToken)
                : [],
            Neighbourhoods = tracking && profileIds.Count > 0
                ? await Read<NeighborhoodProfile>(tracking: true)
                    .Where(area => profileIds.Contains(area.Id))
                    .ToListAsync(cancellationToken)
                : []
        };
    }

    private async Task<Letting> PlanLettingAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var landlords = await Read<LandlordProfile>(tracking)
            .Where(landlord => landlord.OwnerUserId == member)
            .ToListAsync(cancellationToken);
        var ids = landlords.Select(landlord => landlord.Id).ToList();

        var homes = await Read<HousingListing>(tracking)
            .AsSplitQuery()
            .Where(home => ids.Contains(home.LandlordId))
            .ToListAsync(cancellationToken);

        // Everybody else's. Their own go with what they asked for.
        var viewings = await Read<HousingViewing>(tracking)
            .AsSplitQuery()
            .Where(viewing => ids.Contains(viewing.LandlordId) && viewing.SeekerUserId != member)
            .ToListAsync(cancellationToken);

        var requests = await Read<HousingReservation>(tracking)
            .AsSplitQuery()
            .Where(request => ids.Contains(request.LandlordId) && request.SeekerUserId != member)
            .ToListAsync(cancellationToken);

        var reviews = await Read<LandlordReview>(tracking)
            .Where(review => ids.Contains(review.LandlordId) && review.ReviewerId != member)
            .ToListAsync(cancellationToken);

        // What a moderator is looking at stays as it is, and so does whoever lets it. One a moderator suspended has
        // been looked at.
        var suspended = landlords
            .Where(landlord => landlord.Status == LandlordStatus.Suspended)
            .Select(landlord => landlord.Id)
            .ToHashSet();
        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.HousingListing,
            homes.Where(home => home.ModerationState == HousingModerationState.Hidden)
                .Select(home => home.Id.Value)
                .ToList(),
            cancellationToken);
        var held = homes
            .Where(home => waiting.Contains(home.Id.Value) || suspended.Contains(home.LandlordId))
            .ToList();
        var landlordsHeld = landlords
            .Where(landlord => suspended.Contains(landlord.Id) || held.Exists(home => home.LandlordId == landlord.Id))
            .ToList();

        // Whatever became of it, and whether or not the home was deleted since: it is on somebody's own list.
        var dealtWith = viewings.Select(viewing => viewing.ListingId)
            .Concat(requests.Select(request => request.ListingId))
            .Concat(reviews.Select(review => review.ListingId))
            .ToHashSet();
        var livedIn = requests.Where(IsTenancy).Select(request => request.ListingId).ToHashSet();

        var kept = homes.Except(held).Where(home => dealtWith.Contains(home.Id)).ToList();
        var removed = homes.Except(held).Except(kept).ToList();

        var keptIds = kept.Select(home => home.Id).ToHashSet();
        var emptied = keptIds.Concat(removed.Select(home => home.Id)).ToList();
        var heldLandlordIds = landlordsHeld.Select(landlord => landlord.Id).ToHashSet();
        var heldIds = held.Select(home => home.Id).ToList();
        var complaintsOver = _erasure.IsComplaintsPeriodOver(member.Value);

        return new Letting
        {
            ComplaintsOver = complaintsOver,
            ReportsAbout = complaintsOver
                ? await Read<HousingReport>(tracking)
                    .Where(report => ids.Contains(report.LandlordId) && !heldIds.Contains(report.ListingId))
                    .ToListAsync(cancellationToken)
                : [],
            NotesAbout = complaintsOver ? kept.SelectMany(home => home.ModerationNotes).ToList() : [],

            Landlords = landlords.Count - landlordsHeld.Count,
            LandlordsClosing = landlords
                .Where(landlord => !landlord.IsDeleted
                                   && landlord.Status is not (LandlordStatus.Closed or LandlordStatus.Suspended))
                .ToList(),
            LandlordsToForget = landlords
                .Except(landlordsHeld)
                .Where(landlord => landlord.HoldsOwnersDetails)
                .ToList(),
            UnderReview = held.Count + landlordsHeld.Count,

            Closing = homes
                .Where(home => !home.IsDeleted && home.Status != HousingListingStatus.Archived)
                .ToList(),
            Removed = removed,
            Kept = kept.Count(home => !livedIn.Contains(home.Id)),
            LivedIn = kept.Count(home => livedIn.Contains(home.Id)),
            ToForget = kept.Where(home => home.HoldsLandlordsDetails).ToList(),
            Figures = await Read<HousingAnalytics>(tracking)
                .Where(figures => emptied.Contains(figures.ListingId))
                .ToListAsync(cancellationToken),

            Viewings = viewings,
            ViewingsToForget = viewings
                .Where(viewing => keptIds.Contains(viewing.ListingId) && viewing.HoldsWordsOfLandlord(member))
                .ToList(),
            Requests = requests,
            RequestsToForget = requests
                .Where(request => keptIds.Contains(request.ListingId) && request.HoldsWordsOf(member))
                .ToList(),
            RepliesToForget = reviews
                .Where(review => review.Response is not null && !heldLandlordIds.Contains(review.LandlordId))
                .ToList()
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
        Deleted(HousingPrivacy.ViewingsAskedDataSet, plan.Seeking.Viewings.Count),
        Deleted(HousingPrivacy.RequestsMadeDataSet, plan.Seeking.RequestsRemoved.Count),
        Retained(HousingPrivacy.TenanciesDataSet, plan.Seeking.Tenancies, HousingPrivacy.TenanciesReason),
        Anonymized(HousingPrivacy.TenancyWordsDataSet, plan.Seeking.TenanciesToForget.Count),
        Deleted(HousingPrivacy.ReviewsDataSet, plan.Seeking.Reviews.Count),
        Deleted(HousingPrivacy.InsightsDataSet, plan.Insights.Written.Count),
        Deleted(HousingPrivacy.EndorsementsDataSet, plan.Insights.Endorsements.Count),
        Deleted(HousingPrivacy.HomesDataSet, plan.Letting.Removed.Count),
        Retained(HousingPrivacy.HomesKeptDataSet, plan.Letting.Kept, HousingPrivacy.HomesKeptReason),
        Retained(HousingPrivacy.HomesLivedInDataSet, plan.Letting.LivedIn, HousingPrivacy.HomesLivedInReason),
        Deleted(HousingPrivacy.FiguresDataSet, plan.Letting.Figures.Count),
        Retained(HousingPrivacy.LandlordDataSet, plan.Letting.Landlords, HousingPrivacy.LandlordReason),
        Anonymized(
            HousingPrivacy.LandlordDetailsDataSet,
            plan.Letting.LandlordsToForget.Count + plan.Letting.ToForget.Count + plan.Letting.ViewingsToForget.Count
            + plan.Letting.RequestsToForget.Count),
        Deleted(HousingPrivacy.RepliesDataSet, plan.Letting.RepliesToForget.Count),
        KeptUntil.ReviewEnds(
            HousingPrivacy.Module,
            HousingPrivacy.UnderReviewDataSet,
            plan.Letting.UnderReview,
            HousingPrivacy.UnderReviewReason),
        Retained(HousingPrivacy.ReportsDataSet, plan.Reports.Count, HousingPrivacy.ReportsReason),
        Retained(HousingPrivacy.ModerationNotesDataSet, plan.ModerationNotes, HousingPrivacy.ModerationNotesReason),
        .. KeptUntil.SafetyRecordsThatGo(HousingPrivacy.Module, plan.Letting.SafetyRecords),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(HousingPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(HousingPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept, with the reason; reported the same on every run that finds it.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(HousingPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(HousingPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required Seeking Seeking { get; init; }

        public required Insights Insights { get; init; }

        public required Letting Letting { get; init; }

        public required List<HousingReport> Reports { get; init; }

        public required int ModerationNotes { get; init; }
    }

    /// <summary>The member as somebody looking for a home.</summary>
    private sealed class Seeking
    {
        /// <summary>Every viewing they asked for. Those still open are called off before they go.</summary>
        public required List<HousingViewing> Viewings { get; init; }

        /// <summary>Every home they asked for. Those still waiting are cancelled, whatever becomes of the row.</summary>
        public required List<HousingReservation> Requests { get; init; }

        public required List<HousingReservation> RequestsRemoved { get; init; }

        public required int Tenancies { get; init; }

        public required List<HousingReservation> TenanciesToForget { get; init; }

        public required List<LandlordReview> Reviews { get; init; }

        /// <summary>The landlords whose rating those reviews are part of. Empty in a preview.</summary>
        public required List<LandlordProfile> Rated { get; init; }
    }

    /// <summary>What the member wrote about neighbourhoods, and what of other people's they agreed with.</summary>
    private sealed class Insights
    {
        public required List<NeighborhoodInsight> Written { get; init; }

        /// <summary>Other people's agreement to what the member wrote. It is about something that will be gone.</summary>
        public required List<NeighborhoodInsightEndorsement> EndorsementsOfWritten { get; init; }

        public required List<NeighborhoodInsightEndorsement> Endorsements { get; init; }

        /// <summary>The insights those are part of the count of. Empty in a preview.</summary>
        public required List<NeighborhoodInsight> AgreedWith { get; init; }

        /// <summary>The neighbourhoods whose count the member's own are part of. Empty in a preview.</summary>
        public required List<NeighborhoodProfile> Neighbourhoods { get; init; }
    }

    /// <summary>The member as a landlord, and what other people did about it.</summary>
    private sealed class Letting
    {
        /// <summary>How many profiles stay, closed and emptied.</summary>
        public required int Landlords { get; init; }

        public required List<LandlordProfile> LandlordsClosing { get; init; }

        public required List<LandlordProfile> LandlordsToForget { get; init; }

        public required int UnderReview { get; init; }

        public required List<HousingListing> Closing { get; init; }

        public required List<HousingListing> Removed { get; init; }

        /// <summary>How many stay for somebody who viewed, asked for or reviewed one.</summary>
        public required int Kept { get; init; }

        /// <summary>How many stay for somebody who lives in one or signed for it.</summary>
        public required int LivedIn { get; init; }

        /// <summary>Of both.</summary>
        public required List<HousingListing> ToForget { get; init; }

        public required List<HousingAnalytics> Figures { get; init; }

        /// <summary>Other people's viewings of their homes.</summary>
        public required List<HousingViewing> Viewings { get; init; }

        public required List<HousingViewing> ViewingsToForget { get; init; }

        public required List<HousingReservation> Requests { get; init; }

        public required List<HousingReservation> RequestsToForget { get; init; }

        public required List<LandlordReview> RepliesToForget { get; init; }

        public required bool ComplaintsOver { get; init; }

        /// <summary>What other people reported about their homes. Empty while a complaint may need it.</summary>
        public required List<HousingReport> ReportsAbout { get; init; }

        /// <summary>What moderators wrote about the homes that stay. The same.</summary>
        public required List<HousingModerationNote> NotesAbout { get; init; }

        public int? SafetyRecords => ComplaintsOver ? ReportsAbout.Count + NotesAbout.Count : null;
    }
}

/// <summary>
/// Gives a member back what they told Housing, as somebody looking for a home and as a landlord (22 Dec 2026, PR 5b).
/// <para>
/// <b>Both sides of it, and one side's words.</b> A viewing and a request say what was asked for, when, and what became
/// of it; the messages and reasons in them are the member's own. What the other person wrote is theirs, and so is
/// their name: no other member's identifier or name is in here.
/// </para>
/// <para>
/// <b>A landlord's own address is, and a home somebody visited is only named.</b> Where to meet is the landlord's to
/// have back and not the visitor's: it may be somebody's door.
/// </para>
/// </summary>
public sealed class HousingDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public HousingDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => HousingPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var landlords = await Rows<LandlordProfile>()
            .Where(landlord => landlord.OwnerUserId == member)
            .OrderBy(landlord => landlord.CreatedAt)
            .ToListAsync(cancellationToken);
        var landlordIds = landlords.Select(landlord => landlord.Id).ToList();

        var homes = await Rows<HousingListing>()
            .AsSplitQuery()
            .Where(home => landlordIds.Contains(home.LandlordId))
            .OrderBy(home => home.CreatedAt)
            .ToListAsync(cancellationToken);

        var viewingsAsked = await Rows<HousingViewing>()
            .AsSplitQuery()
            .Where(viewing => viewing.SeekerUserId == member)
            .OrderBy(viewing => viewing.CreatedAt)
            .ToListAsync(cancellationToken);

        var viewingsReceived = await Rows<HousingViewing>()
            .AsSplitQuery()
            .Where(viewing => landlordIds.Contains(viewing.LandlordId) && viewing.SeekerUserId != member)
            .OrderBy(viewing => viewing.CreatedAt)
            .ToListAsync(cancellationToken);

        var requestsMade = await Rows<HousingReservation>()
            .AsSplitQuery()
            .Where(request => request.SeekerUserId == member)
            .OrderBy(request => request.CreatedAt)
            .ToListAsync(cancellationToken);

        var requestsReceived = await Rows<HousingReservation>()
            .AsSplitQuery()
            .Where(request => landlordIds.Contains(request.LandlordId) && request.SeekerUserId != member)
            .OrderBy(request => request.CreatedAt)
            .ToListAsync(cancellationToken);

        var reviews = await Rows<LandlordReview>()
            .Where(review => review.ReviewerId == member)
            .OrderBy(review => review.CreatedAt)
            .ToListAsync(cancellationToken);

        var replied = await Rows<LandlordReview>()
            .Where(review => landlordIds.Contains(review.LandlordId) && review.Response != null)
            .OrderBy(review => review.CreatedAt)
            .ToListAsync(cancellationToken);

        var insights = await Rows<NeighborhoodInsight>()
            .Where(insight => insight.AuthorId == member)
            .OrderBy(insight => insight.CreatedAt)
            .ToListAsync(cancellationToken);

        var endorsements = await Rows<NeighborhoodInsightEndorsement>()
            .Where(endorsement => endorsement.MemberId == member)
            .OrderBy(endorsement => endorsement.CreatedAt)
            .ToListAsync(cancellationToken);

        var reports = await Rows<HousingReport>()
            .Where(report => report.ReportedBy == member)
            .OrderBy(report => report.CreatedAt)
            .ToListAsync(cancellationToken);

        var titles = await TitlesAsync(
            [
                .. viewingsAsked.Select(viewing => viewing.ListingId),
                .. viewingsReceived.Select(viewing => viewing.ListingId),
                .. requestsMade.Select(request => request.ListingId),
                .. requestsReceived.Select(request => request.ListingId),
                .. reviews.Select(review => review.ListingId),
                .. replied.Select(review => review.ListingId),
                .. reports.Select(report => report.ListingId),
            ],
            cancellationToken);

        var agreedIds = endorsements.Select(endorsement => endorsement.InsightId).ToList();
        var agreedWith = await Rows<NeighborhoodInsight>()
            .Where(insight => agreedIds.Contains(insight.Id))
            .ToDictionaryAsync(insight => insight.Id, cancellationToken);

        var places = await PlacesAsync([.. insights, .. agreedWith.Values], cancellationToken);

        return
        [
            Section(HousingPrivacy.LandlordDataSetExported, landlords.Select(Landlord)),
            Section(HousingPrivacy.HomesDataSetExported, homes.Select(Home)),
            Section(
                HousingPrivacy.ViewingsAskedDataSet,
                viewingsAsked.Select(viewing => Viewing(viewing, member, titles, asLandlord: false))),
            Section(
                HousingPrivacy.ViewingsReceivedDataSet,
                viewingsReceived.Select(viewing => Viewing(viewing, member, titles, asLandlord: true))),
            Section(
                HousingPrivacy.RequestsMadeDataSet,
                requestsMade.Select(request => Request(request, member, titles, asLandlord: false))),
            Section(
                HousingPrivacy.RequestsReceivedDataSet,
                requestsReceived.Select(request => Request(request, member, titles, asLandlord: true))),
            Section(
                HousingPrivacy.ReviewsDataSet,
                reviews.Select(review => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["home"] = titles.GetValueOrDefault(review.ListingId),
                    ["rating"] = review.Rating,
                    ["title"] = review.Title,
                    ["review"] = review.Body,
                    ["status"] = review.Status.ToString(),
                    ["writtenAt"] = review.CreatedAt,
                    ["editedAt"] = review.EditedAt,
                })),
            Section(
                HousingPrivacy.RepliesDataSet,
                replied.Select(review => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["home"] = titles.GetValueOrDefault(review.ListingId),
                    ["reply"] = review.Response,
                    ["repliedAt"] = review.RespondedAt,
                })),
            Section(
                HousingPrivacy.InsightsDataSet,
                insights.Select(insight => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["place"] = PlaceOf(insight, places),
                    ["latitude"] = insight.Latitude,
                    ["longitude"] = insight.Longitude,
                    ["about"] = insight.Category.ToString(),
                    ["label"] = insight.Label,
                    ["insight"] = insight.Body,
                    ["status"] = insight.Status.ToString(),
                    ["whatWeToldYouAboutIt"] = insight.DecisionNote,
                    ["peopleWhoAgree"] = insight.EndorsementCount,
                    ["writtenAt"] = insight.CreatedAt,
                    ["decidedAt"] = insight.DecidedAt,
                    ["deletedAt"] = insight.DeletedAt,
                })),
            Section(
                HousingPrivacy.EndorsementsDataSet,
                endorsements.Select(endorsement => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    // Which one it was, and not what somebody else wrote in it.
                    ["place"] = agreedWith.TryGetValue(endorsement.InsightId, out var insight)
                        ? PlaceOf(insight, places)
                        : null,
                    ["about"] = agreedWith.GetValueOrDefault(endorsement.InsightId)?.Category.ToString(),
                    ["agreedAt"] = endorsement.CreatedAt,
                })),
            Section(
                HousingPrivacy.ReportsDataSet,
                reports.Select(report => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["home"] = titles.GetValueOrDefault(report.ListingId),
                    ["reason"] = report.Reason.ToString(),
                    ["detail"] = report.Detail,
                    ["status"] = report.Status.ToString(),
                    ["reportedAt"] = report.CreatedAt,
                    ["decidedAt"] = report.ResolvedAt,
                })),
            Withheld(HousingPrivacy.MeetingPlacesWithheldDataSet, HousingPrivacy.MeetingPlacesWithheldReason),
            Withheld(HousingPrivacy.ModerationNotesWithheldDataSet, HousingPrivacy.ModerationNotesWithheldReason),
            Withheld(HousingPrivacy.ModerationStateWithheldDataSet, HousingPrivacy.ModerationStateWithheldReason),
            Withheld(HousingPrivacy.ReportDecisionsWithheldDataSet, HousingPrivacy.ModerationNotesWithheldReason),
        ];
    }

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    /// <summary>What each home is called. Absent for one that is gone for good.</summary>
    private async Task<Dictionary<HousingListingId, string>> TitlesAsync(
        IEnumerable<HousingListingId> homes, CancellationToken cancellationToken)
    {
        var ids = homes.Distinct().ToList();

        return await Rows<HousingListing>()
            .Where(home => ids.Contains(home.Id))
            .Select(home => new { home.Id, Title = home.Title.Value })
            .ToDictionaryAsync(row => row.Id, row => row.Title, cancellationToken);
    }

    /// <summary>What each neighbourhood is called, for an insight written about one rather than at a point.</summary>
    private async Task<Dictionary<Guid, string>> PlacesAsync(
        IEnumerable<NeighborhoodInsight> insights, CancellationToken cancellationToken)
    {
        var areas = insights.Select(insight => insight.AreaId).OfType<Guid>().Distinct().ToList();

        return await Rows<NeighborhoodProfile>()
            .Where(area => areas.Contains(area.AreaId))
            .Select(area => new { area.AreaId, area.Name })
            .ToDictionaryAsync(row => row.AreaId, row => row.Name, cancellationToken);
    }

    private static string? PlaceOf(NeighborhoodInsight insight, Dictionary<Guid, string> places) =>
        insight.PlaceName ?? (insight.AreaId is { } area ? places.GetValueOrDefault(area) : null);

    // ── As a landlord ────────────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Landlord(LandlordProfile landlord) =>
        new(StringComparer.Ordinal)
        {
            ["landlordId"] = landlord.Id.Value,
            ["name"] = landlord.Identity.DisplayName,
            ["link"] = landlord.Slug.Value,
            ["kind"] = landlord.Identity.Kind.ToString(),
            ["legalName"] = landlord.Identity.LegalName,
            ["registrationNumber"] = landlord.Identity.RegistrationNumber,
            ["about"] = landlord.Bio,
            ["country"] = landlord.PrimaryCountryCode,
            ["phone"] = landlord.Contact.PhoneNumber,
            ["email"] = landlord.Contact.Email,
            ["website"] = landlord.Contact.WebsiteUrl,
            ["contactDetailsArePublic"] = landlord.Contact.ShowPublicly,
            ["logoMediaId"] = landlord.LogoMediaId,
            ["businessPageId"] = landlord.ProviderId,
            ["status"] = landlord.Status.ToString(),
            ["suspensionReason"] = landlord.SuspensionReason,
            ["verification"] = landlord.TrustMark.State.ToString(),
            ["verificationReason"] = landlord.TrustMark.Reason,
            ["verificationDecidedAt"] = landlord.TrustMark.DecidedAt,
            ["homesListed"] = landlord.Statistics.TotalListings,
            ["homesOnTheMarket"] = landlord.Statistics.ActiveListings,
            ["homesLet"] = landlord.Statistics.CompletedLets,
            ["viewingsAskedFor"] = landlord.Statistics.ViewingRequests,
            ["viewingsYouAnswered"] = landlord.Statistics.ViewingsAnswered,
            ["viewingsYouMissed"] = landlord.Statistics.NoShowCount,
            ["lastAnsweredAt"] = landlord.Statistics.LastRespondedAt,
            ["reviews"] = landlord.ReviewSummary.TotalReviews,
            ["createdAt"] = landlord.CreatedAt,
            ["deletedAt"] = landlord.DeletedAt,
        };

    private static Dictionary<string, object?> Home(HousingListing home) =>
        new(StringComparer.Ordinal)
        {
            ["homeId"] = home.Id.Value,
            ["title"] = home.Title.Value,
            ["link"] = home.Slug.Value,
            ["summary"] = home.Description.Summary,
            ["description"] = home.Description.Body,
            ["kind"] = home.AccommodationTypeKey,
            ["rent"] = home.Price.Amount,
            ["currency"] = home.Price.CurrencyCode,
            ["rentIsPer"] = home.Price.Period.ToString(),
            ["deposit"] = home.Price.DepositAmount,
            ["isNegotiable"] = home.Price.IsNegotiable,
            ["utilitiesIncluded"] = home.Price.UtilitiesIncluded,
            ["internetIncluded"] = home.Price.InternetIncluded,
            ["bedrooms"] = home.Capacity.Bedrooms,
            ["bathrooms"] = home.Capacity.Bathrooms,
            ["mostPeople"] = home.Capacity.MaximumOccupants,
            ["squareMetres"] = home.Capacity.FloorAreaSquareMetres,
            ["units"] = home.Availability.TotalUnits,
            ["unitsReserved"] = home.Availability.ReservedUnits,
            ["unitsLet"] = home.Availability.OccupiedUnits,
            ["availableFrom"] = home.Availability.AvailableFrom,
            ["availableUntil"] = home.Availability.AvailableUntil,
            ["shortestStayInNights"] = home.Availability.MinimumStayNights,
            ["longestStayInNights"] = home.Availability.MaximumStayNights,
            ["addressLine1"] = home.Address.Line1,
            ["addressLine2"] = home.Address.Line2,
            ["postalCode"] = home.Address.PostalCode,
            ["latitude"] = home.Address.Latitude,
            ["longitude"] = home.Address.Longitude,
            ["whoSeesTheAddress"] = home.Address.Visibility.ToString(),
            ["country"] = home.Location.CountryCode,
            ["region"] = home.Location.RegionName,
            ["city"] = home.Location.CityName,
            ["neighbourhood"] = home.Location.NeighborhoodName,
            ["shortStays"] = home.StayPolicy.AcceptsShortStay,
            ["longStays"] = home.StayPolicy.AcceptsLongStay,
            ["suitsStudents"] = home.StayPolicy.IsStudentFriendly,
            ["suitsFamilies"] = home.StayPolicy.IsFamilyFriendly,
            ["isShared"] = home.StayPolicy.IsSharedAccommodation,
            ["lookingForAFlatmate"] = home.StayPolicy.IsLookingForRoommate,
            ["flatmate"] = home.RoommatePreferences.IsEmpty ? null : Flatmate(home.RoommatePreferences),
            ["lease"] = home.LeaseType.ToString(),
            ["furnished"] = home.FurnishedStatus.ToString(),
            ["parking"] = home.Parking.ToString(),
            ["smoking"] = home.SmokingPolicy.ToString(),
            ["pets"] = home.PetPolicy.ToString(),
            ["viewingFirst"] = home.RequiresViewingBeforeReservation,
            ["amenities"] = List(home.Amenities, amenity => new(StringComparer.Ordinal)
            {
                ["name"] = amenity.AmenityKey,
                ["note"] = amenity.Note,
            }),
            ["houseRules"] = home.HouseRules.Select(rule => rule.Text).ToList(),
            ["photos"] = List(home.MediaReferences, photo => new(StringComparer.Ordinal)
            {
                ["mediaId"] = photo.MediaId,
                ["role"] = photo.Role.ToString(),
                ["caption"] = photo.Caption,
            }),

            // Which page each link opens, and what the home says beside it.
            ["linkedBusinesses"] = List(home.ProviderReferences, link => new(StringComparer.Ordinal)
            {
                ["businessPageId"] = link.ProviderId,
                ["name"] = link.ProviderName,
                ["role"] = link.Role,
            }),
            ["linkedGuides"] = List(home.GuideReferences, link => new(StringComparer.Ordinal)
            {
                ["guideId"] = link.GuideId,
                ["title"] = link.Title,
                ["link"] = link.Slug,
            }),
            ["status"] = home.Status.ToString(),
            ["visibility"] = home.Visibility.ToString(),
            ["verification"] = home.TrustMark.State.ToString(),
            ["verificationReason"] = home.TrustMark.Reason,
            ["verificationDecidedAt"] = home.TrustMark.DecidedAt,
            ["views"] = home.Engagement.ViewCount,
            ["saves"] = home.Engagement.SaveCount,
            ["viewingRequests"] = home.Engagement.ViewingRequestCount,
            ["requests"] = home.Engagement.ReservationCount,
            ["enquiries"] = home.Engagement.EnquiryCount,
            ["createdAt"] = home.CreatedAt,
            ["publishedAt"] = home.PublishedAt,
            ["letAt"] = home.OccupiedAt,
            ["deletedAt"] = home.DeletedAt,
        };

    private static Dictionary<string, object?> Flatmate(RoommatePreferences wanted) =>
        new(StringComparer.Ordinal)
        {
            ["gender"] = wanted.GenderPreference.ToString(),
            ["occupation"] = wanted.Occupation.ToString(),
            ["youngest"] = wanted.MinimumAge,
            ["oldest"] = wanted.MaximumAge,
            ["smoking"] = wanted.SmokingPolicy.ToString(),
            ["pets"] = wanted.PetPolicy.ToString(),
            ["noise"] = wanted.NoiseTolerance.ToString(),
            ["nationality"] = wanted.NationalityPreference,
            ["languages"] = wanted.Languages.ToList(),
        };

    // ── Between the two ──────────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Viewing(
        HousingViewing viewing, UserId member, Dictionary<HousingListingId, string> titles, bool asLandlord) =>
        new(StringComparer.Ordinal)
        {
            ["home"] = titles.GetValueOrDefault(viewing.ListingId),
            ["status"] = viewing.Status.ToString(),
            ["askedFor"] = viewing.Window.PreferredAt,
            ["agreedFor"] = viewing.Window.ConfirmedAt,
            ["minutes"] = viewing.Window.DurationMinutes,
            ["isByVideo"] = viewing.Window.IsVirtual,

            // Only a landlord can write it, so it is theirs to have back.
            ["whereYouAskedThemToMeet"] = asLandlord ? viewing.Window.Place : null,
            ["yourMessage"] = asLandlord ? null : viewing.Message,
            ["yourReason"] = viewing.ClosedBy == member ? viewing.ClosureReason : null,
            ["landlordDidNotCome"] = viewing.LandlordFailedToAttend,
            ["askedAt"] = viewing.CreatedAt,
            ["answeredAt"] = viewing.RespondedAt,
            ["heldAt"] = viewing.CompletedAt,
            ["endedAt"] = viewing.ClosedAt,
        };

    private static Dictionary<string, object?> Request(
        HousingReservation request, UserId member, Dictionary<HousingListingId, string> titles, bool asLandlord) =>
        new(StringComparer.Ordinal)
        {
            ["home"] = titles.GetValueOrDefault(request.ListingId),
            ["status"] = request.Status.ToString(),
            ["units"] = request.Units,
            ["people"] = request.Terms.Occupants,
            ["moveIn"] = request.Terms.MoveInDate,
            ["moveOut"] = request.Terms.MoveOutDate,
            ["agreedRent"] = request.Terms.AgreedRent,
            ["agreedDeposit"] = request.Terms.AgreedDeposit,
            ["currency"] = request.Terms.CurrencyCode,
            ["rentIsPer"] = request.Terms.Period.ToString(),
            ["lease"] = request.Terms.LeaseType.ToString(),
            ["yourMessage"] = asLandlord ? null : request.Message,
            ["yourReason"] = request.ClosedBy == member ? request.ClosureReason : null,
            ["askedAt"] = request.CreatedAt,
            ["acceptedAt"] = request.AcceptedAt,
            ["signedAt"] = request.LeaseSignedAt,
            ["movedInAt"] = request.OccupiedAt,
            ["endedAt"] = request.ClosedAt,
        };

    private static List<Dictionary<string, object?>> List<T>(
        IEnumerable<T> rows, Func<T, Dictionary<string, object?>> record) =>
        rows.Select(record).ToList();

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(HousingPrivacy.Module, dataSet, [.. records]);

    private static ExportSection Withheld(string dataSet, string reason) =>
        ExportSection.Withheld(HousingPrivacy.Module, dataSet, reason);
}
