using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Marketplace.Application.Services;
using Diaspora.Modules.Marketplace.Domain.Analytics;
using Diaspora.Modules.Marketplace.Domain.Conversations;
using Diaspora.Modules.Marketplace.Domain.Enums;
using Diaspora.Modules.Marketplace.Domain.Identifiers;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Marketplace.Domain.Offers;
using Diaspora.Modules.Marketplace.Domain.Promotions;
using Diaspora.Modules.Marketplace.Domain.Reports;
using Diaspora.Modules.Marketplace.Domain.Reservations;
using Diaspora.Modules.Marketplace.Domain.Reviews;
using Diaspora.Modules.Marketplace.Domain.Saved;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.Modules.Marketplace.Domain.ValueObjects;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.Platform.Services.Abstractions;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Marketplace.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class MarketplacePrivacy
{
    public const string Module = MarketplaceModuleMetadata.Name;

    // As somebody buying.
    public const string OffersMadeDataSet = "offers you made";
    public const string ReservationsMadeDataSet = "reservations you made";
    public const string PurchasesDataSet = "things you bought";
    public const string PurchaseWordsDataSet = "what you wrote about the things you bought";
    public const string SavedDataSet = "saved listings";
    public const string ReviewsDataSet = "reviews you wrote about sellers";

    // As somebody selling.
    public const string ListingsDataSet = "listings nobody else dealt with";
    public const string ListingsKeptDataSet = "listings other people made an offer on, reserved or reviewed";
    public const string FiguresDataSet = "figures and promotions of your listings";
    public const string SellerDataSet = "your seller profile";
    public const string SellerDetailsDataSet = "your details on that profile and those listings, and what you wrote to buyers";
    public const string RepliesDataSet = "your replies to reviews";
    public const string UnderReviewDataSet = "listings and a seller profile under review";

    public const string ConversationsDataSet = "conversations about listings";
    public const string ReportsDataSet = "listing reports you filed";
    public const string ModerationNotesDataSet = "moderation notes you wrote about listings";

    // In the export only.
    public const string SellerDataSetExported = "seller profile";
    public const string ListingsDataSetExported = "your listings";
    public const string OffersReceivedDataSet = "offers on your listings";
    public const string ReservationsReceivedDataSet = "reservations of your listings";
    public const string PromotionsDataSet = "promotions of your listings";
    public const string MeetingPlacesWithheldDataSet = "where you agreed to meet";
    public const string ModerationNotesWithheldDataSet = "moderation notes on your listings";
    public const string ModerationStateWithheldDataSet = "report counts and moderation state of your listings";
    public const string ReportDecisionsWithheldDataSet = "moderators' notes on the reports you filed";

    /// <summary>What a buyer reads on their offer, their reservation and the listing itself, once its seller has gone.</summary>
    public const string SellerClosedReason = MarketplaceListing.ForgottenDescription;

    public const string PurchasesReason =
        "A finished purchase is the seller's record of what they sold as well. It shows you as a deleted member.";

    public const string ListingsKeptReason =
        "They are closed, and the people waiting for an answer are told. They stay, with a title and a price and nothing "
        + "else of yours, so that everybody who dealt with you can still see what for.";

    public const string SellerReason =
        "It is closed, and nobody can open it. It stays because other people's offers, purchases and reviews may point "
        + "to it. One that was a person rather than a business no longer has a name on it.";

    /// <summary>
    /// It says what goes and not that all of it does: a listing that somebody else dealt with, and the profile, stay
    /// when the review has ended, closed and emptied like the others.
    /// </summary>
    public const string UnderReviewReason =
        "Closed to buyers, and under review. Your details on them are deleted when the review ends.";

    public const string ConversationsReason =
        "The people you wrote to keep the conversation; it shows you as a deleted member.";

    public const string ReportsReason =
        "Kept word for word, for whoever is responsible for what you reported. They no longer say that it was you.";

    public const string ModerationNotesReason =
        "Notes written as staff belong to the record of what they are about, and stay with it.";

    public const string MeetingPlacesWithheldReason =
        "Either of you may have written them, and one may be where somebody else lives.";

    public const string ModerationNotesWithheldReason = "Moderators' notes are the safety team's private record.";

    public const string ModerationStateWithheldReason =
        "How often something was reported, and whether it is held for review, is the safety team's record.";
}

/// <summary>
/// Erases what a member did in Marketplace, on both sides of it: bought, and sold (22 Dec 2026, PR 5b).
/// <para>
/// <b>What somebody else is waiting on ends first</b>, through the domain, so that they hear it from the platform:
/// an open offer is withdrawn, an active reservation cancelled and its stock put back on sale, whichever side of it
/// the member was on.
/// </para>
/// <para>
/// <b>As a buyer, everything goes but a finished purchase.</b> That one is the seller's record of a sale, with the
/// offer it came from, and stays without the words the member wrote on it. A review they wrote goes, and the
/// seller's rating is counted again without it.
/// </para>
/// <para>
/// <b>A listing somebody else made an offer on, reserved or reviewed stays, archived.</b> Their own record holds no
/// copy of its title, so without it their list would name nothing. It keeps its title, its price and the country it
/// was sold in, which a listing cannot be without; the words, the pictures, the place and the contact details go. A
/// listing nobody else dealt with is purged, with its photographs, figures and promotions.
/// </para>
/// <para>
/// <b>The seller profile stays, closed and emptied</b>, because reviews and purchases point at it. The reviews are
/// their authors' and stay; the replies were the member's and go. A person's name goes; a business keeps its own.
/// </para>
/// <para>
/// <b>Left as it is:</b> a listing a moderator has taken down for review, and whoever sells it, beyond closing them
/// (Q13). One a moderator has removed for good is erased like any other, and so is one that nobody still has to decide
/// about when the erasure is run again (<see cref="IErasureReviews"/>, 23 Dec 2026). <b>Reports they filed</b> stay
/// word for word and no longer say whose they are: one member may report a listing once, and a unique index says so.
/// <b>Conversations about a listing</b> stay for the other person, as every conversation does. <b>When nobody can
/// complain any more</b> (<see cref="IErasureContext.IsComplaintsPeriodOver"/>, 23 Dec 2026) the reports about their
/// listings go, and so does what moderators wrote about the ones that stay.
/// </para>
/// <para>
/// A logo and a banner are held by the seller's page (23 Dec 2026), and Media's own erasure takes them as it takes a
/// profile picture. They are not erased by the identifier written here, which used to be whatever the app sent.
/// </para>
/// </summary>
public sealed class MarketplaceDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly IErasurePurge _purge;
    private readonly MarketplaceMediaClaimer _media;
    private readonly IAuditStampScrubber _stamps;
    private readonly IErasureReviews _reviews;
    private readonly IErasureContext _erasure;
    private readonly IGuidGenerator _guids;
    private readonly IClock _clock;

    public MarketplaceDataErasureProvider(
        DiasporaDbContext dbContext,
        IErasurePurge purge,
        MarketplaceMediaClaimer media,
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

    public string Module => MarketplacePrivacy.Module;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        // Before anything goes: what each message has to say is read from the rows as they are.
        await EndAsync(member, plan, cancellationToken);
        await RemoveAsync(member, plan, cancellationToken);

        // Whether or not a report was found: a run that stopped in between has already cut the link that finds it.
        await _stamps.ScrubAsync<ListingReport>(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>
    /// The first phase: everything somebody else is waiting on comes to an end, and nothing of theirs is for sale
    /// any more.
    /// </summary>
    private Task EndAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                var now = _clock.UtcNow;

                EndTheirBuying(member, plan.Buying, now);
                CloseTheirSelling(plan.Selling, now);

                plan.Reports.ForEach(report => report.ForgetReporter());

                return Task.CompletedTask;
            },
            cancellationToken);

    private void EndTheirBuying(UserId member, Buying buying, DateTimeOffset now)
    {
        foreach (var offer in buying.Offers.Where(offer => offer.IsOpen))
        {
            offer.Withdraw(member, reason: null, now, _guids.NewSequentialGuid());
        }

        foreach (var reservation in buying.Reservations.Where(reservation => reservation.IsHoldingStock))
        {
            reservation.Cancel(member, reason: null, now, _guids.NewSequentialGuid());
        }
    }

    private void CloseTheirSelling(Selling selling, DateTimeOffset now)
    {
        foreach (var offer in selling.Offers.Where(offer => offer.IsOpen))
        {
            offer.EndWithSeller(MarketplacePrivacy.SellerClosedReason, now, _guids.NewSequentialGuid());
        }

        foreach (var reservation in selling.Reservations.Where(reservation => reservation.IsHoldingStock))
        {
            reservation.EndWithSeller(MarketplacePrivacy.SellerClosedReason, now, _guids.NewSequentialGuid());
        }

        // Those that go for good as well: being archived is what ends the advertising paid for a listing, and
        // nothing listens for one that is deleted.
        selling.Closing.ForEach(
            listing => listing.MoveTo(ListingStatus.Archived, now, changedBy: null, MarketplacePrivacy.SellerClosedReason));
        selling.SellersClosing.ForEach(seller => seller.Close(now));
    }

    /// <summary>
    /// The second phase: the stored photographs first, then what goes for good, and what says who they were from
    /// what stays.
    /// </summary>
    private Task RemoveAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            async () =>
            {
                foreach (var listing in plan.Selling.Removed.Concat(plan.Selling.ToForget))
                {
                    await _media.EraseAsync(listing.Id.Value, cancellationToken);
                }

                await RemoveTheirBuyingAsync(member, plan.Buying, cancellationToken);
                RemoveTheirSelling(member, plan.Selling);
            },
            cancellationToken);

    private async Task RemoveTheirBuyingAsync(UserId member, Buying buying, CancellationToken cancellationToken)
    {
        // In the save that takes the reviews, so that a run which stops before it still finds them: nothing counts
        // a rating again on a timer, and a seller would keep the stars for good.
        var others = await RatingsWithoutAsync(member, buying.Rated, cancellationToken);
        buying.Rated.ForEach(seller => seller.ApplyReviewSummary(SellerReviewSummary.FromRatings(others[seller.Id])));

        _dbContext.Set<SellerReview>().RemoveRange(buying.Reviews);

        // Said before the row goes, as when they take one off their list themselves: the listing counts them.
        buying.Saved.ForEach(saved => saved.NoteRemoved());
        _dbContext.Set<SavedListing>().RemoveRange(buying.Saved);

        _purge.PurgeRange(buying.OffersRemoved);
        _purge.PurgeRange(buying.ReservationsRemoved);

        buying.OffersToForget.ForEach(offer => offer.ForgetWordsOf(OfferParty.Buyer));
        buying.PurchasesToForget.ForEach(reservation => reservation.ForgetWordsOf(member));
    }

    /// <summary>What everybody else gave each seller. From the reviews, and never from the rating as it stands.</summary>
    private async Task<ILookup<SellerProfileId, int>> RatingsWithoutAsync(
        UserId member, List<SellerProfile> sellers, CancellationToken cancellationToken)
    {
        var ids = sellers.Select(seller => seller.Id).ToList();

        var ratings = await Read<SellerReview>(tracking: false)
            .Where(review => ids.Contains(review.SellerId)
                             && review.ReviewerId != member
                             && review.Status == SellerReviewStatus.Published)
            .Select(review => new { review.SellerId, review.Rating })
            .ToListAsync(cancellationToken);

        return ratings.ToLookup(row => row.SellerId, row => row.Rating);
    }

    private void RemoveTheirSelling(UserId member, Selling selling)
    {
        var now = _clock.UtcNow;

        // What else on the platform points at a listing lets go of it when it hears that it was deleted, and a
        // purge says nothing. Those the member deleted themselves have said so already.
        selling.Removed
            .Where(listing => !listing.IsDeleted)
            .ToList()
            .ForEach(listing => listing.MarkDeleted(now, userId: null));

        _purge.PurgeRange(selling.Removed);
        _dbContext.Set<SavedListing>().RemoveRange(selling.SavesOfRemoved);
        _dbContext.Set<ListingAnalytics>().RemoveRange(selling.Figures);
        _dbContext.Set<ListingPromotion>().RemoveRange(selling.Promotions);
        _dbContext.Set<ListingReport>().RemoveRange(selling.ReportsAbout);
        _dbContext.RemoveRange(selling.NotesAbout);

        selling.OffersToForget.ForEach(offer => offer.ForgetWordsOf(OfferParty.Seller));
        selling.ReservationsToForget.ForEach(reservation => reservation.ForgetWordsOf(member));
        selling.RepliesToForget.ForEach(review => review.ForgetResponse());
        selling.ToForget.ForEach(listing => listing.ForgetSeller());
        selling.SellersToForget.ForEach(seller => seller.ForgetOwner(MemberProfile.ErasedDisplayName));
    }

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken) =>
        new()
        {
            Buying = await PlanBuyingAsync(member, tracking, cancellationToken),
            Selling = await PlanSellingAsync(member, tracking, cancellationToken),
            Conversations = await Read<ListingConversation>(tracking: false)
                .CountAsync(row => row.BuyerUserId == member || row.SellerUserId == member, cancellationToken),
            Reports = await Read<ListingReport>(tracking)
                .Where(report => report.ReporterId == member)
                .ToListAsync(cancellationToken),
            ModerationNotes = await Read<MarketplaceListing>(tracking: false)
                .SelectMany(listing => listing.ModerationNotes)
                .CountAsync(note => note.AuthorId == member, cancellationToken)
        };

    private async Task<Buying> PlanBuyingAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var offers = await Read<ListingOffer>(tracking)
            .AsSplitQuery()
            .Where(offer => offer.BuyerUserId == member)
            .ToListAsync(cancellationToken);

        var reservations = await Read<ListingReservation>(tracking)
            .AsSplitQuery()
            .Where(reservation => reservation.BuyerUserId == member)
            .ToListAsync(cancellationToken);

        var reviews = await Read<SellerReview>(tracking)
            .Where(review => review.ReviewerId == member)
            .ToListAsync(cancellationToken);

        // A purchase, and the offer it was agreed in.
        var purchases = reservations.Where(reservation => reservation.Status == ReservationStatus.Completed).ToList();
        var agreed = purchases.Select(reservation => reservation.OfferId).OfType<ListingOfferId>().ToHashSet();
        var offersKept = offers.Where(offer => agreed.Contains(offer.Id)).ToList();

        var ratedIds = reviews.Select(review => review.SellerId).Distinct().ToList();

        return new Buying
        {
            Offers = offers,
            OffersRemoved = offers.Except(offersKept).ToList(),
            OffersToForget = offersKept.Where(offer => offer.HoldsWordsOf(OfferParty.Buyer)).ToList(),
            Reservations = reservations,
            ReservationsRemoved = reservations.Except(purchases).ToList(),
            Purchases = purchases.Count,
            PurchasesToForget = purchases.Where(reservation => reservation.HoldsWordsOf(member)).ToList(),
            Saved = await Read<SavedListing>(tracking)
                .Where(saved => saved.UserId == member)
                .ToListAsync(cancellationToken),
            Reviews = reviews,

            // Read to settle their ratings, which a preview does not do.
            Rated = tracking && ratedIds.Count > 0
                ? await Read<SellerProfile>(tracking: true)
                    .Where(seller => ratedIds.Contains(seller.Id))
                    .ToListAsync(cancellationToken)
                : []
        };
    }

    private async Task<Selling> PlanSellingAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        var sellers = await Read<SellerProfile>(tracking)
            .Where(seller => seller.OwnerUserId == member)
            .ToListAsync(cancellationToken);
        var ids = sellers.Select(seller => seller.Id).ToList();

        var listings = await Read<MarketplaceListing>(tracking)
            .AsSplitQuery()
            .Where(listing => ids.Contains(listing.SellerId))
            .ToListAsync(cancellationToken);

        // Everybody else's. Their own go with what they bought.
        var offers = await Read<ListingOffer>(tracking)
            .AsSplitQuery()
            .Where(offer => ids.Contains(offer.SellerId) && offer.BuyerUserId != member)
            .ToListAsync(cancellationToken);

        var reservations = await Read<ListingReservation>(tracking)
            .AsSplitQuery()
            .Where(reservation => ids.Contains(reservation.SellerId) && reservation.BuyerUserId != member)
            .ToListAsync(cancellationToken);

        var reviews = await Read<SellerReview>(tracking)
            .Where(review => ids.Contains(review.SellerId) && review.ReviewerId != member)
            .ToListAsync(cancellationToken);

        // What a moderator is looking at stays as it is, and so does whoever sells it. One a moderator removed has
        // been looked at.
        var suspended = sellers
            .Where(seller => seller.Status == SellerStatus.Suspended)
            .Select(seller => seller.Id)
            .ToHashSet();
        var waiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.MarketplaceListing,
            listings.Where(listing => listing.ModerationState == ListingModerationState.Hidden)
                .Select(listing => listing.Id.Value)
                .ToList(),
            cancellationToken);
        var held = listings
            .Where(listing => waiting.Contains(listing.Id.Value) || suspended.Contains(listing.SellerId))
            .ToList();
        var sellersHeld = sellers
            .Where(seller => suspended.Contains(seller.Id) || held.Exists(listing => listing.SellerId == seller.Id))
            .ToList();

        // Whatever became of it, and whether or not the listing was deleted since: it is on somebody's own list.
        var dealtWith = offers.Select(offer => offer.ListingId)
            .Concat(reservations.Select(reservation => reservation.ListingId))
            .Concat(reviews.Select(review => review.ListingId))
            .ToHashSet();
        var kept = listings.Except(held).Where(listing => dealtWith.Contains(listing.Id)).ToList();
        var removed = listings.Except(held).Except(kept).ToList();

        var keptIds = kept.Select(listing => listing.Id).ToHashSet();
        var removedIds = removed.Select(listing => listing.Id).ToList();
        var emptied = keptIds.Concat(removedIds).ToList();
        var heldSellerIds = sellersHeld.Select(seller => seller.Id).ToHashSet();
        var heldIds = held.Select(listing => listing.Id).ToList();
        var complaintsOver = _erasure.IsComplaintsPeriodOver(member.Value);

        return new Selling
        {
            ComplaintsOver = complaintsOver,
            ReportsAbout = complaintsOver
                ? await Read<ListingReport>(tracking)
                    .Where(report => ids.Contains(report.SellerId) && !heldIds.Contains(report.ListingId))
                    .ToListAsync(cancellationToken)
                : [],
            NotesAbout = complaintsOver ? kept.SelectMany(listing => listing.ModerationNotes).ToList() : [],

            Sellers = sellers.Count - sellersHeld.Count,
            SellersClosing = sellers
                .Where(seller => !seller.IsDeleted
                                 && seller.Status is not (SellerStatus.Closed or SellerStatus.Suspended))
                .ToList(),
            SellersToForget = sellers.Except(sellersHeld).Where(seller => seller.HoldsOwnersDetails).ToList(),
            UnderReview = held.Count + sellersHeld.Count,

            Closing = listings
                .Where(listing => !listing.IsDeleted && listing.Status != ListingStatus.Archived)
                .ToList(),
            Removed = removed,
            Kept = kept.Count,
            ToForget = kept.Where(listing => listing.HoldsSellersDetails).ToList(),
            SavesOfRemoved = await Read<SavedListing>(tracking)
                .Where(saved => removedIds.Contains(saved.ListingId) && saved.UserId != member)
                .ToListAsync(cancellationToken),
            Figures = await Read<ListingAnalytics>(tracking)
                .Where(analytics => emptied.Contains(analytics.ListingId))
                .ToListAsync(cancellationToken),
            Promotions = await Read<ListingPromotion>(tracking)
                .Where(promotion => emptied.Contains(promotion.ListingId))
                .ToListAsync(cancellationToken),

            Offers = offers,
            OffersToForget = offers
                .Where(offer => keptIds.Contains(offer.ListingId) && offer.HoldsWordsOf(OfferParty.Seller))
                .ToList(),
            Reservations = reservations,
            ReservationsToForget = reservations
                .Where(reservation => keptIds.Contains(reservation.ListingId) && reservation.HoldsWordsOf(member))
                .ToList(),
            RepliesToForget = reviews
                .Where(review => review.Response is not null && !heldSellerIds.Contains(review.SellerId))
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
        Deleted(MarketplacePrivacy.OffersMadeDataSet, plan.Buying.OffersRemoved.Count),
        Deleted(MarketplacePrivacy.ReservationsMadeDataSet, plan.Buying.ReservationsRemoved.Count),
        Retained(MarketplacePrivacy.PurchasesDataSet, plan.Buying.Purchases, MarketplacePrivacy.PurchasesReason),
        Anonymized(
            MarketplacePrivacy.PurchaseWordsDataSet,
            plan.Buying.OffersToForget.Count + plan.Buying.PurchasesToForget.Count),
        Deleted(MarketplacePrivacy.SavedDataSet, plan.Buying.Saved.Count),
        Deleted(MarketplacePrivacy.ReviewsDataSet, plan.Buying.Reviews.Count),
        Deleted(MarketplacePrivacy.ListingsDataSet, plan.Selling.Removed.Count),
        Retained(MarketplacePrivacy.ListingsKeptDataSet, plan.Selling.Kept, MarketplacePrivacy.ListingsKeptReason),
        Deleted(MarketplacePrivacy.FiguresDataSet, plan.Selling.Figures.Count + plan.Selling.Promotions.Count),
        Retained(MarketplacePrivacy.SellerDataSet, plan.Selling.Sellers, MarketplacePrivacy.SellerReason),
        Anonymized(
            MarketplacePrivacy.SellerDetailsDataSet,
            plan.Selling.SellersToForget.Count + plan.Selling.ToForget.Count + plan.Selling.OffersToForget.Count
            + plan.Selling.ReservationsToForget.Count),
        Deleted(MarketplacePrivacy.RepliesDataSet, plan.Selling.RepliesToForget.Count),
        KeptUntil.ReviewEnds(
            MarketplacePrivacy.Module,
            MarketplacePrivacy.UnderReviewDataSet,
            plan.Selling.UnderReview,
            MarketplacePrivacy.UnderReviewReason),
        Retained(
            MarketplacePrivacy.ConversationsDataSet, plan.Conversations, MarketplacePrivacy.ConversationsReason),
        Retained(MarketplacePrivacy.ReportsDataSet, plan.Reports.Count, MarketplacePrivacy.ReportsReason),
        Retained(
            MarketplacePrivacy.ModerationNotesDataSet, plan.ModerationNotes, MarketplacePrivacy.ModerationNotesReason),
        .. KeptUntil.SafetyRecordsThatGo(MarketplacePrivacy.Module, plan.Selling.SafetyRecords),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(MarketplacePrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count) =>
        new(MarketplacePrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Anonymized, count);

    /// <summary>Kept, with the reason; reported the same on every run that finds it.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(MarketplacePrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(MarketplacePrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required Buying Buying { get; init; }

        public required Selling Selling { get; init; }

        public required int Conversations { get; init; }

        public required List<ListingReport> Reports { get; init; }

        public required int ModerationNotes { get; init; }
    }

    /// <summary>The member as somebody buying.</summary>
    private sealed class Buying
    {
        /// <summary>Every offer they made. Those still open are withdrawn, whatever becomes of the row.</summary>
        public required List<ListingOffer> Offers { get; init; }

        public required List<ListingOffer> OffersRemoved { get; init; }

        public required List<ListingOffer> OffersToForget { get; init; }

        public required List<ListingReservation> Reservations { get; init; }

        public required List<ListingReservation> ReservationsRemoved { get; init; }

        public required int Purchases { get; init; }

        public required List<ListingReservation> PurchasesToForget { get; init; }

        public required List<SavedListing> Saved { get; init; }

        public required List<SellerReview> Reviews { get; init; }

        /// <summary>The sellers whose rating those reviews are part of. Empty in a preview.</summary>
        public required List<SellerProfile> Rated { get; init; }
    }

    /// <summary>The member as somebody selling, and what other people did about it.</summary>
    private sealed class Selling
    {
        /// <summary>How many profiles stay, closed and emptied.</summary>
        public required int Sellers { get; init; }

        public required List<SellerProfile> SellersClosing { get; init; }

        public required List<SellerProfile> SellersToForget { get; init; }

        public required int UnderReview { get; init; }

        public required List<MarketplaceListing> Closing { get; init; }

        public required List<MarketplaceListing> Removed { get; init; }

        public required int Kept { get; init; }

        public required List<MarketplaceListing> ToForget { get; init; }

        public required List<SavedListing> SavesOfRemoved { get; init; }

        public required List<ListingAnalytics> Figures { get; init; }

        public required List<ListingPromotion> Promotions { get; init; }

        /// <summary>Other people's offers on their listings.</summary>
        public required List<ListingOffer> Offers { get; init; }

        public required List<ListingOffer> OffersToForget { get; init; }

        public required List<ListingReservation> Reservations { get; init; }

        public required List<ListingReservation> ReservationsToForget { get; init; }

        public required List<SellerReview> RepliesToForget { get; init; }

        public required bool ComplaintsOver { get; init; }

        /// <summary>What other people reported about their listings. Empty while a complaint may need it.</summary>
        public required List<ListingReport> ReportsAbout { get; init; }

        /// <summary>What moderators wrote about the listings that stay. The same.</summary>
        public required List<ListingModerationNote> NotesAbout { get; init; }

        public int? SafetyRecords => ComplaintsOver ? ReportsAbout.Count + NotesAbout.Count : null;
    }
}

/// <summary>
/// Gives a member back what they told Marketplace, as somebody buying and as somebody selling (22 Dec 2026, PR 5b).
/// <para>
/// <b>Both sides of a deal, and one side's words.</b> An offer and a reservation say what was agreed, when, and which
/// side each step was; the messages and reasons in them are the member's own. What the other person wrote is theirs,
/// and so is their name: no other member's identifier or name is in here.
/// </para>
/// </summary>
public sealed class MarketplaceDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public MarketplaceDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => MarketplacePrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var sellers = await Rows<SellerProfile>()
            .Where(seller => seller.OwnerUserId == member)
            .OrderBy(seller => seller.CreatedAt)
            .ToListAsync(cancellationToken);
        var sellerIds = sellers.Select(seller => seller.Id).ToList();

        var listings = await Rows<MarketplaceListing>()
            .AsSplitQuery()
            .Where(listing => sellerIds.Contains(listing.SellerId))
            .OrderBy(listing => listing.CreatedAt)
            .ToListAsync(cancellationToken);

        var offersMade = await Rows<ListingOffer>()
            .AsSplitQuery()
            .Where(offer => offer.BuyerUserId == member)
            .OrderBy(offer => offer.CreatedAt)
            .ToListAsync(cancellationToken);

        var offersReceived = await Rows<ListingOffer>()
            .AsSplitQuery()
            .Where(offer => sellerIds.Contains(offer.SellerId) && offer.BuyerUserId != member)
            .OrderBy(offer => offer.CreatedAt)
            .ToListAsync(cancellationToken);

        var reservationsMade = await Rows<ListingReservation>()
            .AsSplitQuery()
            .Where(reservation => reservation.BuyerUserId == member)
            .OrderBy(reservation => reservation.CreatedAt)
            .ToListAsync(cancellationToken);

        var reservationsReceived = await Rows<ListingReservation>()
            .AsSplitQuery()
            .Where(reservation => sellerIds.Contains(reservation.SellerId) && reservation.BuyerUserId != member)
            .OrderBy(reservation => reservation.CreatedAt)
            .ToListAsync(cancellationToken);

        var saved = await Rows<SavedListing>()
            .Where(row => row.UserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var reviews = await Rows<SellerReview>()
            .Where(review => review.ReviewerId == member)
            .OrderBy(review => review.CreatedAt)
            .ToListAsync(cancellationToken);

        var replied = await Rows<SellerReview>()
            .Where(review => sellerIds.Contains(review.SellerId) && review.Response != null)
            .OrderBy(review => review.CreatedAt)
            .ToListAsync(cancellationToken);

        var promotions = await Rows<ListingPromotion>()
            .Where(promotion => sellerIds.Contains(promotion.SellerId))
            .OrderBy(promotion => promotion.StartsAt)
            .ToListAsync(cancellationToken);

        var conversations = await Rows<ListingConversation>()
            .Where(row => row.BuyerUserId == member || row.SellerUserId == member)
            .OrderBy(row => row.CreatedAt)
            .ToListAsync(cancellationToken);

        var reports = await Rows<ListingReport>()
            .Where(report => report.ReporterId == member)
            .OrderBy(report => report.CreatedAt)
            .ToListAsync(cancellationToken);

        var titles = await TitlesAsync(
            [
                .. offersMade.Select(offer => offer.ListingId),
                .. offersReceived.Select(offer => offer.ListingId),
                .. reservationsMade.Select(reservation => reservation.ListingId),
                .. reservationsReceived.Select(reservation => reservation.ListingId),
                .. saved.Select(row => row.ListingId),
                .. reviews.Select(review => review.ListingId),
                .. replied.Select(review => review.ListingId),
                .. promotions.Select(promotion => promotion.ListingId),
                .. conversations.Select(row => row.ListingId),
                .. reports.Select(report => report.ListingId),
            ],
            cancellationToken);

        return
        [
            Section(MarketplacePrivacy.SellerDataSetExported, sellers.Select(Seller)),
            Section(MarketplacePrivacy.ListingsDataSetExported, listings.Select(Listing)),
            Section(
                MarketplacePrivacy.OffersMadeDataSet,
                offersMade.Select(offer => Offer(offer, OfferParty.Buyer, member, titles))),
            Section(
                MarketplacePrivacy.OffersReceivedDataSet,
                offersReceived.Select(offer => Offer(offer, OfferParty.Seller, member, titles))),
            Section(
                MarketplacePrivacy.ReservationsMadeDataSet,
                reservationsMade.Select(reservation => Reservation(reservation, member, titles))),
            Section(
                MarketplacePrivacy.ReservationsReceivedDataSet,
                reservationsReceived.Select(reservation => Reservation(reservation, member, titles))),
            Section(
                MarketplacePrivacy.SavedDataSet,
                saved.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(row.ListingId),
                    ["note"] = row.Note,
                    ["tellMeWhenThePriceChanges"] = row.NotifyOnPriceChange,
                    ["savedAt"] = row.CreatedAt,
                })),
            Section(
                MarketplacePrivacy.ReviewsDataSet,
                reviews.Select(review => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(review.ListingId),
                    ["rating"] = review.Rating,
                    ["title"] = review.Title,
                    ["review"] = review.Body,
                    ["status"] = review.Status.ToString(),
                    ["writtenAt"] = review.CreatedAt,
                    ["editedAt"] = review.EditedAt,
                })),
            Section(
                MarketplacePrivacy.RepliesDataSet,
                replied.Select(review => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(review.ListingId),
                    ["reply"] = review.Response,
                    ["repliedAt"] = review.RespondedAt,
                })),
            Section(
                MarketplacePrivacy.PromotionsDataSet,
                promotions.Select(promotion => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(promotion.ListingId),
                    ["kind"] = promotion.Kind.ToString(),
                    ["startsAt"] = promotion.StartsAt,
                    ["endsAt"] = promotion.EndsAt,
                    ["cancelledAt"] = promotion.CancelledAt,
                })),
            Section(
                MarketplacePrivacy.ConversationsDataSet,
                conversations.Select(row => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(row.ListingId),
                    ["youWereThe"] = row.BuyerUserId == member ? "buyer" : "seller",
                    ["yourFirstMessage"] = row.BuyerUserId == member ? row.OpeningNote : null,
                    ["status"] = row.Status.ToString(),
                    ["startedAt"] = row.CreatedAt,
                    ["lastActivityAt"] = row.LastActivityAt,
                    ["closedAt"] = row.ClosedAt,
                })),
            Section(
                MarketplacePrivacy.ReportsDataSet,
                reports.Select(report => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["listing"] = titles.GetValueOrDefault(report.ListingId),
                    ["reason"] = report.Reason.ToString(),
                    ["detail"] = report.Detail,
                    ["status"] = report.Status.ToString(),
                    ["reportedAt"] = report.CreatedAt,
                    ["decidedAt"] = report.ResolvedAt,
                })),
            Withheld(MarketplacePrivacy.MeetingPlacesWithheldDataSet, MarketplacePrivacy.MeetingPlacesWithheldReason),
            Withheld(
                MarketplacePrivacy.ModerationNotesWithheldDataSet, MarketplacePrivacy.ModerationNotesWithheldReason),
            Withheld(
                MarketplacePrivacy.ModerationStateWithheldDataSet, MarketplacePrivacy.ModerationStateWithheldReason),
            Withheld(
                MarketplacePrivacy.ReportDecisionsWithheldDataSet, MarketplacePrivacy.ModerationNotesWithheldReason),
        ];
    }

    private IQueryable<T> Rows<T>()
        where T : class =>
        _dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking();

    /// <summary>What each listing is called. Absent for one that is gone for good.</summary>
    private async Task<Dictionary<MarketplaceListingId, string>> TitlesAsync(
        IEnumerable<MarketplaceListingId> listings, CancellationToken cancellationToken)
    {
        var ids = listings.Distinct().ToList();

        return await Rows<MarketplaceListing>()
            .Where(listing => ids.Contains(listing.Id))
            .Select(listing => new { listing.Id, Title = listing.Title.Value })
            .ToDictionaryAsync(row => row.Id, row => row.Title, cancellationToken);
    }

    // ── As somebody selling ──────────────────────────────────────────────────────────────────

    private static Dictionary<string, object?> Seller(SellerProfile seller) =>
        new(StringComparer.Ordinal)
        {
            ["sellerId"] = seller.Id.Value,
            ["name"] = seller.Identity.DisplayName,
            ["link"] = seller.Slug.Value,
            ["kind"] = seller.Identity.Kind.ToString(),
            ["legalName"] = seller.Identity.LegalName,
            ["registrationNumber"] = seller.Identity.RegistrationNumber,
            ["about"] = seller.Identity.Bio,
            ["country"] = seller.PrimaryCountryCode,
            ["phone"] = seller.Contact.Phone,
            ["email"] = seller.Contact.Email,
            ["website"] = seller.Contact.Website,
            ["contactPreference"] = seller.Contact.Preference.ToString(),
            ["logoMediaId"] = seller.LogoMediaId,
            ["bannerMediaId"] = seller.BannerMediaId,
            ["businessPageId"] = seller.ProviderId,
            ["status"] = seller.Status.ToString(),
            ["suspensionReason"] = seller.SuspensionReason,
            ["verification"] = seller.TrustMark.State.ToString(),
            ["verificationReason"] = seller.TrustMark.Reason,
            ["verifiedAt"] = seller.TrustMark.VerifiedAt,
            ["verificationChangedAt"] = seller.TrustMark.ChangedAt,
            ["listingsPublished"] = seller.Statistics.PublishedListings,
            ["listingsSold"] = seller.Statistics.SoldListings,
            ["reservationsCompleted"] = seller.Statistics.CompletedReservations,
            ["reservationsCancelled"] = seller.Statistics.CancelledReservations,
            ["offersAccepted"] = seller.Statistics.AcceptedOffers,
            ["reviews"] = seller.ReviewSummary.TotalReviews,
            ["createdAt"] = seller.CreatedAt,
            ["deletedAt"] = seller.DeletedAt,
        };

    private static Dictionary<string, object?> Listing(MarketplaceListing listing) =>
        new(StringComparer.Ordinal)
        {
            ["listingId"] = listing.Id.Value,
            ["title"] = listing.Title.Value,
            ["link"] = listing.Slug.Value,
            ["description"] = listing.Description.Body,
            ["category"] = listing.CategoryKey,
            ["type"] = listing.ListingType.ToString(),
            ["condition"] = listing.Condition.ToString(),
            ["price"] = listing.Price.Amount,
            ["currency"] = listing.Price.CurrencyCode,
            ["isNegotiable"] = listing.Price.IsNegotiable,
            ["lowestOfferYouWouldTake"] = listing.Price.MinimumOffer,
            ["quantity"] = listing.Inventory.Quantity,
            ["sold"] = listing.Inventory.Sold,
            ["country"] = listing.Location.CountryCode,
            ["region"] = listing.Location.RegionName,
            ["city"] = listing.Location.CityName,
            ["neighbourhood"] = listing.Location.Neighbourhood,
            ["latitude"] = listing.Latitude,
            ["longitude"] = listing.Longitude,
            ["offersPickup"] = listing.Fulfillment.OffersPickup,
            ["offersDelivery"] = listing.Fulfillment.OffersDelivery,
            ["offersShipping"] = listing.Fulfillment.OffersShipping,
            ["deliveryNotes"] = listing.Fulfillment.Notes,
            ["brand"] = listing.Product.Brand,
            ["model"] = listing.Product.Model,
            ["sku"] = listing.Product.Sku,
            ["year"] = listing.Product.Year,
            ["contactPreference"] = listing.ContactPreference.ToString(),
            ["details"] = List(listing.Attributes, attribute => new(StringComparer.Ordinal)
            {
                ["name"] = attribute.DisplayName ?? attribute.Key,
                ["value"] = attribute.Value,
            }),
            ["tags"] = listing.Tags.Select(tag => tag.Slug).ToList(),
            ["photos"] = List(listing.MediaReferences, photo => new(StringComparer.Ordinal)
            {
                ["mediaId"] = photo.MediaId,
                ["role"] = photo.Role.ToString(),
                ["caption"] = photo.Caption,
            }),

            // Which page each link opens, and what the seller wrote beside it.
            ["linkedBusinesses"] = List(listing.ProviderReferences, link => new(StringComparer.Ordinal)
            {
                ["businessPageId"] = link.ProviderId,
                ["role"] = link.Role,
                ["note"] = link.Note,
            }),
            ["linkedGuides"] = List(listing.GuideReferences, link => new(StringComparer.Ordinal)
            {
                ["guideId"] = link.GuideId,
                ["label"] = link.Label,
            }),
            ["status"] = listing.Status.ToString(),
            ["visibility"] = listing.Visibility.ToString(),
            ["closureReason"] = listing.ClosureReason,
            ["verification"] = listing.TrustMark.State.ToString(),
            ["verificationReason"] = listing.TrustMark.Reason,
            ["verifiedAt"] = listing.TrustMark.VerifiedAt,
            ["verificationChangedAt"] = listing.TrustMark.ChangedAt,
            ["views"] = listing.Engagement.ViewCount,
            ["saves"] = listing.Engagement.SaveCount,
            ["shares"] = listing.Engagement.ShareCount,
            ["createdAt"] = listing.CreatedAt,
            ["publishedAt"] = listing.PublishedAt,
            ["expiresAt"] = listing.ExpiresAt,
            ["soldAt"] = listing.SoldAt,
            ["archivedAt"] = listing.ArchivedAt,
            ["deletedAt"] = listing.DeletedAt,
        };

    // ── Between the two ──────────────────────────────────────────────────────────────────────

    /// <summary>A negotiation as one side of it may have it: every step of both, and only their own words.</summary>
    private static Dictionary<string, object?> Offer(
        ListingOffer offer, OfferParty side, UserId member, Dictionary<MarketplaceListingId, string> titles) =>
        new(StringComparer.Ordinal)
        {
            ["listing"] = titles.GetValueOrDefault(offer.ListingId),
            ["status"] = offer.Status.ToString(),
            ["amount"] = offer.Terms.Amount,
            ["currency"] = offer.Terms.CurrencyCode,
            ["quantity"] = offer.Terms.Quantity,
            ["steps"] = List(offer.History, step => new(StringComparer.Ordinal)
            {
                ["by"] = step.Party == side ? "you" : "the other side",
                ["step"] = step.Action.ToString(),
                ["amount"] = step.Amount,
                ["quantity"] = step.Quantity,

                // Accepting repeats the words it accepts, which may be the other side's.
                ["yourMessage"] = step.Party == side && step.Action != NegotiationAction.Accepted ? step.Message : null,
                ["at"] = step.OccurredAt,
            }),
            ["yourReason"] = offer.SettledBy == member ? offer.SettlementReason : null,
            ["madeAt"] = offer.CreatedAt,
            ["expiresAt"] = offer.ExpiresAt,
            ["endedAt"] = offer.SettledAt,
        };

    private static Dictionary<string, object?> Reservation(
        ListingReservation reservation, UserId member, Dictionary<MarketplaceListingId, string> titles) =>
        new(StringComparer.Ordinal)
        {
            ["listing"] = titles.GetValueOrDefault(reservation.ListingId),
            ["status"] = reservation.Status.ToString(),
            ["quantity"] = reservation.Quantity,
            ["agreedAmount"] = reservation.AgreedAmount,
            ["currency"] = reservation.CurrencyCode,
            ["collectFrom"] = reservation.Window.From,
            ["collectUntil"] = reservation.Window.Until,
            ["yourReason"] = reservation.ClosedBy == member ? reservation.ClosureReason : null,
            ["reservedAt"] = reservation.CreatedAt,
            ["acknowledgedAt"] = reservation.AcknowledgedAt,
            ["completedAt"] = reservation.CompletedAt,
            ["endedAt"] = reservation.ClosedAt,
        };

    private static List<Dictionary<string, object?>> List<T>(
        IEnumerable<T> rows, Func<T, Dictionary<string, object?>> record) =>
        rows.Select(record).ToList();

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(MarketplacePrivacy.Module, dataSet, [.. records]);

    private static ExportSection Withheld(string dataSet, string reason) =>
        ExportSection.Withheld(MarketplacePrivacy.Module, dataSet, reason);
}
