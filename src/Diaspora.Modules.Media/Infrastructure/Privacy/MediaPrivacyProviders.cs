using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Modules.Media.Application.Services;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Persistence;
using Diaspora.Persistence.Auditing;
using Diaspora.Persistence.ChangeTracking;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using Microsoft.EntityFrameworkCore;

namespace Diaspora.Modules.Media.Infrastructure.Privacy;

/// <summary>The module's name in a privacy receipt, and the data sets it holds about a member.</summary>
internal static class MediaPrivacy
{
    public const string Module = MediaModuleMetadata.Name;

    public const string UnusedUploadsDataSet = "uploads you never used or had deleted";
    public const string ProfilePicturesDataSet = "profile pictures and covers";
    public const string UploadRecordsDataSet = "records of your uploads";
    public const string CollectionsDataSet = "collections of files you made";
    public const string AttachedCollectionsDataSet = "collections of files for what other people keep";
    public const string AccessDataSet = "access to files other people gave you";
    public const string AttachedFilesDataSet = "files attached to what other people keep";
    public const string FileDetailsDataSet = "names and captions on files that are kept";
    public const string FilesUnderReviewDataSet = "files under review";
    public const string IdentityDocumentsDataSet = "identity documents and selfies";
    public const string ListingPhotosDataSet = "photos on marketplace and housing listings";

    public const string UploadsDataSet = "files you uploaded";
    public const string StorageWithheldDataSet = "where your files are stored, and their fingerprints";
    public const string ScansWithheldDataSet = "security checks on your files";

    /// <summary>
    /// True of the preview as well as the receipt: the preview is asked before the modules those files belong to
    /// have deleted anything.
    /// </summary>
    public const string AttachedFilesReason =
        "Attached to something other people keep, such as a message or a business page. "
        + "Files on anything that is deleted go with it.";

    /// <summary>True of the preview as well as the receipt, for the reason above.</summary>
    public const string AttachedCollectionsReason =
        "They belong to what they are shown on, such as a business page, and no longer say that you made them. "
        + "One for anything that is deleted goes with it.";

    /// <summary>The owner's words for content Q13 holds (21 Dec 2026).</summary>
    public const string UnderReviewReason = "Under review; deleted when the review ends.";

    /// <summary>
    /// Marketplace's and Housing's to erase, and they are asked first. True of the preview as well as the receipt,
    /// for the reason above: what is left when this module is asked belongs to one under review.
    /// </summary>
    public const string ListingPhotosReason =
        "They go with the listing or home they are on. One that is under review keeps them until the review ends.";

    public const string StorageWithheldReason =
        "They say nothing about you, and could be used to reach or recognise a file from outside the app.";

    public const string ScansWithheldReason =
        "What a security check found, and why a file was held back, is the safety team's record.";
}

/// <summary>
/// Erases the files a member uploaded, after every content module has taken the ones attached to what it deleted
/// (22 Dec 2026, PR 5a).
/// <para>
/// <b>Deleted for good, the stored files first</b> (<see cref="MediaEraser"/>): what they uploaded and never
/// used, what they had already deleted, their own profile pictures and covers, and every upload they started,
/// with the parts an unfinished one left. The collections they made go too, and so does the access other people
/// gave them to a file. A collection is only an order to show files in: nothing but the collection route reads it,
/// and a file that somebody else put in one stays theirs.
/// </para>
/// <para>
/// <b>Except a collection for something that stays</b> (23 Dec 2026): the gallery of a business with a team is part of
/// that business, and only forgets who made it. The module that owns the thing takes its collections with it, so what
/// is found here belongs to something that is still there.
/// </para>
/// <para>
/// <b>So do identity documents and selfies</b> (23 Dec 2026, PR 6). Trust takes the ones a check names before this
/// runs, through <see cref="MemberFileEraser"/>, so what is found here was uploaded for a check and never sent.
/// </para>
/// <para>
/// <b>Only what this member uploaded.</b> An owner is an identifier the uploader sent, and nothing checked it: a
/// file somebody else uploaded as this member's profile picture is somebody else's file.
/// </para>
/// <para>
/// <b>A file attached to what other people keep stays with it</b>: a photograph in a conversation, the logo of a
/// business with a team, a picture in a guide somebody else built on. What the file does not show goes from its
/// row: the name the member gave it, and the description and caption they wrote. Each module keeps its own copy
/// of anything it does show, such as the name of a document in a conversation. Where a photograph was taken is not
/// in the row at all.
/// </para>
/// <para>
/// <b>Left as they are, and said so:</b> a file a moderator took down (Q13), and the photographs of a listing or a
/// home. Marketplace and Housing have taken those by now, except from one that is under review.
/// </para>
/// <para>
/// <b>Both only for as long as somebody still has to decide (23 Dec 2026, <see cref="IErasureReviews"/>).</b> After
/// that a file that stayed down goes, whatever it is attached to: it is shown to nobody. So does a photograph that
/// was uploaded for a listing or a home and is still here without a review of that listing or home.
/// </para>
/// </summary>
public sealed class MediaDataErasureProvider : IDataErasureProvider
{
    private readonly DiasporaDbContext _dbContext;
    private readonly MediaEraser _eraser;
    private readonly IAuditStampScrubber _stamps;
    private readonly IErasureReviews _reviews;

    public MediaDataErasureProvider(
        DiasporaDbContext dbContext, MediaEraser eraser, IAuditStampScrubber stamps, IErasureReviews reviews)
    {
        ArgumentNullException.ThrowIfNull(dbContext);
        ArgumentNullException.ThrowIfNull(eraser);
        ArgumentNullException.ThrowIfNull(stamps);
        ArgumentNullException.ThrowIfNull(reviews);

        _dbContext = dbContext;
        _eraser = eraser;
        _stamps = stamps;
        _reviews = reviews;
    }

    public string Module => MediaPrivacy.Module;

    public ErasureStage Stage => ErasureStage.Media;

    public async Task<IReadOnlyList<ErasureResult>> PreviewAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        Results(await PlanAsync(UserId.From(userId), tracking: false, cancellationToken));

    public async Task<IReadOnlyList<ErasureResult>> EraseAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);
        var plan = await PlanAsync(member, tracking: true, cancellationToken);

        // First, so that a store that is out of reach does not keep the words on everything else as well.
        if (plan.ClearsAnything)
        {
            await ClearAsync(member, plan, cancellationToken);
        }

        if (plan.RemovesAnything)
        {
            await RemoveAsync(plan, cancellationToken);
        }

        // Last: a collection that stays would name them in its stamps as well.
        await _stamps.ScrubAsync<MediaCollection>(userId, cancellationToken);

        return Results(plan);
    }

    /// <summary>The first phase: what the files and the collections that stay said about them, and what they could read.</summary>
    private Task ClearAsync(UserId member, Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () =>
            {
                plan.Described.ForEach(asset => asset.ForgetUploadersWords());
                plan.Shared.ForEach(asset => asset.RemoveGrantsTo(member));
                plan.AttachedCollections.ForEach(collection => collection.ForgetWhoMadeIt());

                return Task.CompletedTask;
            },
            cancellationToken);

    /// <summary>The second phase: the stored files, and then every row about them.</summary>
    private Task RemoveAsync(Plan plan, CancellationToken cancellationToken) =>
        _dbContext.SaveStagedAsync(
            () => _eraser.EraseForMemberAsync(
                [.. plan.Unused, .. plan.ProfilePictures, .. plan.IdentityDocuments],
                plan.Collections,
                plan.Uploads,
                cancellationToken),
            cancellationToken);

    // ── The plan ─────────────────────────────────────────────────────────────────────────────

    private async Task<Plan> PlanAsync(UserId member, bool tracking, CancellationToken cancellationToken)
    {
        // Split, because each asset brings its renditions and its grants with it.
        var uploaded = await Read<MediaAsset>(tracking)
            .AsSplitQuery()
            .Where(asset => asset.UploadedBy == member)
            .ToListAsync(cancellationToken);

        var byFate = uploaded.ToLookup(FateOf);
        var attached = byFate[Fate.Attached].ToList();
        var takenDown = byFate[Fate.UnderReview].ToList();
        var listingPhotos = byFate[Fate.ListingPhoto].ToList();

        var takenDownWaiting = await _reviews.StillWaitingAsync(
            member.Value,
            ModerationContentTypes.Media,
            takenDown.Select(asset => asset.Id.Value).ToList(),
            cancellationToken);
        var onListingWaiting = await ListingsWaitingAsync(
            member, listingPhotos, MediaOwnerType.MarketplaceListing, ModerationContentTypes.MarketplaceListing, cancellationToken);
        var onHomeWaiting = await ListingsWaitingAsync(
            member, listingPhotos, MediaOwnerType.HousingListing, ModerationContentTypes.HousingListing, cancellationToken);

        bool IsPhotoWaiting(MediaAsset asset) =>
            (asset.Owner.Type is MediaOwnerType.HousingListing ? onHomeWaiting : onListingWaiting).Contains(asset.Owner.Id);

        var shared = await Read<MediaAsset>(tracking)
            .AsSplitQuery()
            .Where(asset => asset.UploadedBy != member && asset.Grants.Any(grant => grant.GranteeId == member))
            .ToListAsync(cancellationToken);

        var collections = (await Read<MediaCollection>(tracking)
                .Where(collection => collection.CreatedByUser == member)
                .ToListAsync(cancellationToken))
            .ToLookup(BelongsToSomethingElse);

        return new Plan
        {
            // With what nobody shows any more, now that nobody has to look at it either.
            Unused =
            [
                .. byFate[Fate.Unused],
                .. takenDown.Where(asset => !takenDownWaiting.Contains(asset.Id.Value)),
                .. listingPhotos.Where(asset => !IsPhotoWaiting(asset)),
            ],
            ProfilePictures = [.. byFate[Fate.ProfilePicture]],
            Attached = attached.Count,
            Described = attached.Where(asset => asset.HoldsUploadersWords).ToList(),
            UnderReview = takenDownWaiting.Count,
            IdentityDocuments = [.. byFate[Fate.IdentityDocument]],
            ListingPhotos = listingPhotos.Count(IsPhotoWaiting),
            Shared = shared,
            Grants = shared.Sum(asset => asset.Grants.Count(grant => grant.GranteeId == member)),
            Collections = [.. collections[false]],
            AttachedCollections = [.. collections[true]],
            Uploads = await Read<UploadSession>(tracking)
                .Where(session => session.StartedBy == member)
                .ToListAsync(cancellationToken)
        };
    }

    /// <summary>
    /// The listings, or the homes, these photographs were uploaded for that keep them for now. Before the review of a
    /// listing is over that is every one that is left: Marketplace and Housing have taken the rest.
    /// </summary>
    private Task<IReadOnlySet<Guid>> ListingsWaitingAsync(
        UserId member,
        List<MediaAsset> photographs,
        MediaOwnerType ownerType,
        string contentType,
        CancellationToken cancellationToken) =>
        _reviews.StillWaitingAsync(
            member.Value,
            contentType,
            photographs.Where(asset => asset.Owner.Type == ownerType)
                .Select(asset => asset.Owner.Id)
                .Distinct()
                .ToList(),
            cancellationToken);

    /// <summary>
    /// Whether a file goes with the member who uploaded it, and not with what it is attached to. Asked here for a
    /// whole account, and by <see cref="MemberFileEraser"/> for the files another module names.
    /// </summary>
    internal static bool GoesWithItsUploader(MediaAsset asset) =>
        FateOf(asset) is Fate.Unused or Fate.ProfilePicture or Fate.IdentityDocument;

    /// <summary>
    /// What becomes of one file the member uploaded. One they deleted is on its way out whatever it was for:
    /// nothing shows it, and the sweeper would take it within days.
    /// </summary>
    private static Fate FateOf(MediaAsset asset) =>
        asset.IsDeleted || asset.Status is MediaAssetStatus.Deleted
            ? Fate.Unused
            : asset.Owner.Type switch
            {
                // A check and an appeal hold what was sent with them (23 Dec 2026). An identity document or a selfie
                // that was never sent has no owner, and its kind is what tells it from an upload nobody used. What an
                // organisation proved itself with before then is held for it, in a role that is shown to nobody.
                MediaOwnerType.Verification => Fate.IdentityDocument,
                MediaOwnerType.Unassigned when asset.Kind is MediaKind.VerificationDocument => Fate.IdentityDocument,
                _ when asset.Role is MediaReferenceRoles.VerificationEvidence => Fate.IdentityDocument,
                MediaOwnerType.MarketplaceListing or MediaOwnerType.HousingListing => Fate.ListingPhoto,
                _ when asset.IsWithheldByModerator => Fate.UnderReview,

                // A seller's or a landlord's page is one member's own, as their profile is, and both have forgotten
                // their pictures by now.
                MediaOwnerType.UserProfile
                    or MediaOwnerType.SellerProfile
                    or MediaOwnerType.LandlordProfile => Fate.ProfilePicture,

                // Nothing on the platform claims the last four, so nothing shows such a file to anybody.
                MediaOwnerType.Unassigned
                    or MediaOwnerType.Community
                    or MediaOwnerType.Location
                    or MediaOwnerType.AiRequest
                    or MediaOwnerType.Other => Fate.Unused,

                // And a type somebody adds later is kept until it is decided here.
                _ => Fate.Attached
            };

    /// <summary>
    /// Whether a collection is part of something that is not the member's own page. The same line as
    /// <see cref="FateOf"/> draws for a file, and a kind of thing that is added later is kept until it is decided here.
    /// </summary>
    private static bool BelongsToSomethingElse(MediaCollection collection) =>
        collection.Owner.Type is not (
            MediaOwnerType.UserProfile
            or MediaOwnerType.SellerProfile
            or MediaOwnerType.LandlordProfile
            or MediaOwnerType.Verification
            or MediaOwnerType.Unassigned
            or MediaOwnerType.Community
            or MediaOwnerType.Location
            or MediaOwnerType.AiRequest
            or MediaOwnerType.Other);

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
        Deleted(MediaPrivacy.UnusedUploadsDataSet, plan.Unused.Count),
        Deleted(MediaPrivacy.ProfilePicturesDataSet, plan.ProfilePictures.Count),
        Deleted(MediaPrivacy.UploadRecordsDataSet, plan.Uploads.Count),
        Deleted(MediaPrivacy.CollectionsDataSet, plan.Collections.Count),
        Anonymized(
            MediaPrivacy.AttachedCollectionsDataSet,
            plan.AttachedCollections.Count,
            MediaPrivacy.AttachedCollectionsReason),
        Deleted(MediaPrivacy.AccessDataSet, plan.Grants),
        Retained(MediaPrivacy.AttachedFilesDataSet, plan.Attached, MediaPrivacy.AttachedFilesReason),
        Anonymized(MediaPrivacy.FileDetailsDataSet, plan.Described.Count),
        KeptUntil.ReviewEnds(
            MediaPrivacy.Module, MediaPrivacy.FilesUnderReviewDataSet, plan.UnderReview, MediaPrivacy.UnderReviewReason),
        Deleted(MediaPrivacy.IdentityDocumentsDataSet, plan.IdentityDocuments.Count),
        KeptUntil.ReviewEnds(
            MediaPrivacy.Module, MediaPrivacy.ListingPhotosDataSet, plan.ListingPhotos, MediaPrivacy.ListingPhotosReason),
    ];

    private static ErasureResult Deleted(string dataSet, int count) =>
        new(MediaPrivacy.Module, dataSet, count == 0 ? ErasureOutcome.NothingHeld : ErasureOutcome.Deleted, count);

    /// <summary>Kept, with what this run cleared from it gone. A later run finds nothing left to clear.</summary>
    private static ErasureResult Anonymized(string dataSet, int count, string? reason = null) =>
        count == 0
            ? new(MediaPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(MediaPrivacy.Module, dataSet, ErasureOutcome.Anonymized, count, reason);

    /// <summary>Kept under the member's identifier, with the reason; reported the same on every run.</summary>
    private static ErasureResult Retained(string dataSet, int count, string reason) =>
        count == 0
            ? new(MediaPrivacy.Module, dataSet, ErasureOutcome.NothingHeld, 0)
            : new(MediaPrivacy.Module, dataSet, ErasureOutcome.Retained, count, reason);

    private enum Fate
    {
        /// <summary>Attached to something that stays, or to a kind of thing nobody has decided about here.</summary>
        Attached = 0,

        Unused = 1,
        ProfilePicture = 2,
        UnderReview = 3,
        IdentityDocument = 4,
        ListingPhoto = 5
    }

    /// <summary>What one erasure of this member will do, read once.</summary>
    private sealed class Plan
    {
        public required List<MediaAsset> Unused { get; init; }

        public required List<MediaAsset> ProfilePictures { get; init; }

        /// <summary>Files that stay where they are.</summary>
        public required int Attached { get; init; }

        /// <summary>Those of them whose row still says what the member called or wrote about them.</summary>
        public required List<MediaAsset> Described { get; init; }

        public required int UnderReview { get; init; }

        /// <summary>The ones no check of theirs named. Those that one did went with it.</summary>
        public required List<MediaAsset> IdentityDocuments { get; init; }

        public required int ListingPhotos { get; init; }

        /// <summary>Other people's files this member was given access to.</summary>
        public required List<MediaAsset> Shared { get; init; }

        public required int Grants { get; init; }

        /// <summary>The ones that show nobody's page but their own, or nothing.</summary>
        public required List<MediaCollection> Collections { get; init; }

        /// <summary>The ones that are part of something that stays.</summary>
        public required List<MediaCollection> AttachedCollections { get; init; }

        public required List<UploadSession> Uploads { get; init; }

        public bool ClearsAnything => Described.Count + Shared.Count + AttachedCollections.Count > 0;

        public bool RemovesAnything =>
            Unused.Count + ProfilePictures.Count + IdentityDocuments.Count + Collections.Count + Uploads.Count > 0;
    }
}

/// <summary>
/// Gives a member back what they told the platform about the files they uploaded, and the route each file is read
/// from (22 Dec 2026, PR 5a).
/// <para>
/// Every one of them, the ones they deleted and the platform has not yet removed included. Never where a file is
/// stored, its fingerprint or what a scan found; and never another member: whose profile a file was uploaded for
/// is said only when it is theirs, and access they were given does not say who gave it.
/// </para>
/// </summary>
public sealed class MediaDataExportProvider : IDataExportProvider
{
    private readonly DiasporaDbContext _dbContext;

    public MediaDataExportProvider(DiasporaDbContext dbContext)
    {
        ArgumentNullException.ThrowIfNull(dbContext);

        _dbContext = dbContext;
    }

    public string Module => MediaPrivacy.Module;

    public async Task<IReadOnlyList<ExportSection>> ExportAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var member = UserId.From(userId);

        var uploads = await _dbContext.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .AsSplitQuery()
            .Where(asset => asset.UploadedBy == member)
            .OrderBy(asset => asset.CreatedAt)
            .ToListAsync(cancellationToken);

        var sessions = await _dbContext.Set<UploadSession>().AsNoTracking()
            .Where(session => session.StartedBy == member)
            .OrderBy(session => session.CreatedAt)
            .ToListAsync(cancellationToken);

        var collections = await _dbContext.Set<MediaCollection>().AsNoTracking()
            .Where(collection => collection.CreatedByUser == member)
            .OrderBy(collection => collection.CreatedAt)
            .ToListAsync(cancellationToken);

        var shared = await _dbContext.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .AsSplitQuery()
            .Where(asset => asset.Grants.Any(grant => grant.GranteeId == member))
            .OrderBy(asset => asset.CreatedAt)
            .ToListAsync(cancellationToken);

        return
        [
            Section(MediaPrivacy.UploadsDataSet, uploads.Select(asset => Upload(asset, userId))),
            Section(MediaPrivacy.UploadRecordsDataSet, sessions.Select(session => Session(session, userId))),
            Section(MediaPrivacy.CollectionsDataSet, collections.Select(collection => Collection(collection, userId))),
            Section(
                MediaPrivacy.AccessDataSet,
                shared.SelectMany(asset => asset.Grants
                    .Where(grant => grant.GranteeId == member)
                    .Select(grant => new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["mediaId"] = asset.Id.Value,
                        ["access"] = grant.Level.ToString(),
                        ["givenAt"] = grant.GrantedAt,
                        ["expiresAt"] = grant.ExpiresAt,
                        ["endedAt"] = grant.RevokedAt,
                    }))),
            ExportSection.Withheld(
                MediaPrivacy.Module, MediaPrivacy.StorageWithheldDataSet, MediaPrivacy.StorageWithheldReason),
            ExportSection.Withheld(
                MediaPrivacy.Module, MediaPrivacy.ScansWithheldDataSet, MediaPrivacy.ScansWithheldReason),
        ];
    }

    private static Dictionary<string, object?> Upload(MediaAsset asset, Guid member) =>
        new(StringComparer.Ordinal)
        {
            ["mediaId"] = asset.Id.Value,
            ["fileName"] = asset.FileName.Original,
            ["kind"] = asset.Kind.ToString(),
            ["contentType"] = asset.ContentType.Value,
            ["sizeBytes"] = asset.Size.Bytes,
            ["status"] = asset.Status.ToString(),
            ["visibility"] = asset.Visibility.ToString(),
            ["usedFor"] = UsedFor(asset.Owner.Type),
            ["usedForId"] = UsedForId(asset.Owner.Type, asset.Owner.Id, member),
            ["role"] = asset.Role,
            ["description"] = asset.AltText,
            ["caption"] = asset.Caption,
            ["width"] = asset.Metadata.Dimensions?.Width,
            ["height"] = asset.Metadata.Dimensions?.Height,
            ["durationSeconds"] = asset.Metadata.Duration?.TotalSeconds,
            ["pageCount"] = asset.Metadata.PageCount,
            ["content"] = $"{MediaModuleMetadata.RoutePrefix}/{asset.Id.Value}/content",
            ["uploadedAt"] = asset.CreatedAt,
            ["deletedAt"] = asset.DeletedAt,
        };

    private static Dictionary<string, object?> Session(UploadSession session, Guid member) =>
        new(StringComparer.Ordinal)
        {
            ["fileName"] = session.FileName.Original,
            ["kind"] = session.Kind.ToString(),
            ["contentType"] = session.DeclaredContentType.Value,
            ["sizeBytes"] = session.DeclaredSize.Bytes,
            ["status"] = session.Status.ToString(),
            ["percentReceived"] = session.ProgressPercent,
            ["usedFor"] = UsedFor(session.Owner.Type),
            ["usedForId"] = UsedForId(session.Owner.Type, session.Owner.Id, member),
            ["mediaId"] = session.MediaId?.Value,
            ["startedAt"] = session.CreatedAt,
            ["expiresAt"] = session.ExpiresAt,
        };

    private static Dictionary<string, object?> Collection(MediaCollection collection, Guid member) =>
        new(StringComparer.Ordinal)
        {
            ["name"] = collection.Name,
            ["kind"] = collection.Kind.ToString(),
            ["usedFor"] = UsedFor(collection.Owner.Type),
            ["usedForId"] = UsedForId(collection.Owner.Type, collection.Owner.Id, member),
            ["files"] = collection.OrderedItems
                .Select(item => new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["mediaId"] = item.MediaId.Value,
                    ["caption"] = item.Caption,
                })
                .ToList(),
            ["createdAt"] = collection.CreatedAt,
        };

    private static string? UsedFor(MediaOwnerType type) =>
        type is MediaOwnerType.Unassigned ? null : type.ToString();

    /// <summary>
    /// What it was uploaded for. A profile is a member, and an upload can name any: only their own is given.
    /// </summary>
    private static Guid? UsedForId(MediaOwnerType type, Guid ownerId, Guid member) =>
        type is MediaOwnerType.Unassigned || (type is MediaOwnerType.UserProfile && ownerId != member)
            ? null
            : ownerId;

    private static ExportSection Section(string dataSet, IEnumerable<IReadOnlyDictionary<string, object?>> records) =>
        new(MediaPrivacy.Module, dataSet, [.. records]);
}
