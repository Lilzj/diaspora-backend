using Diaspora.Contracts.Media.V1;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Infrastructure.Privacy;
using Diaspora.Persistence;
using Diaspora.Persistence.Atomic;
using Diaspora.Persistence.Auditing;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Diaspora.UnitTests.Media;

/// <summary>
/// Media's own part of an erasure — 22 Dec 2026, PR 5a: which of a member's files go and which stay, and what an
/// object store that fails or is out of reach does to it. What it looks like over HTTP is
/// <c>MediaPrivacyTests</c>' to show.
/// </summary>
public sealed class MediaPrivacyProviderTests
{
    /// <summary>
    /// What an erasure does with a file by what it was uploaded for. Every value is here, so a new one fails the
    /// test until somebody has decided: <c>true</c> means that the file goes.
    /// </summary>
    private static readonly Dictionary<MediaOwnerType, bool> Goes = new()
    {
        [MediaOwnerType.Unassigned] = true,
        [MediaOwnerType.UserProfile] = true,

        // What was sent with a check or an appeal. Trust takes the ones its rows name before Media is asked.
        [MediaOwnerType.Verification] = true,

        // A page of the member's own, like their profile.
        [MediaOwnerType.SellerProfile] = true,
        [MediaOwnerType.LandlordProfile] = true,

        // Housing's and Marketplace's to erase, and said to be still held.
        [MediaOwnerType.HousingListing] = false,
        [MediaOwnerType.MarketplaceListing] = false,

        // Claimed by a module, whose own erasure has already taken those on what it deleted.
        [MediaOwnerType.Provider] = false,
        [MediaOwnerType.Guide] = false,
        [MediaOwnerType.CommunityUpdate] = false,
        [MediaOwnerType.Job] = false,
        [MediaOwnerType.Event] = false,
        [MediaOwnerType.Organization] = false,
        [MediaOwnerType.Message] = false,
        [MediaOwnerType.Comment] = false,
        [MediaOwnerType.GrantApplication] = false,
        [MediaOwnerType.Fundraiser] = false,
        [MediaOwnerType.FundraiserUpdate] = false,

        // Claimed by no module, so nothing shows one to anybody.
        [MediaOwnerType.Community] = true,
        [MediaOwnerType.Location] = true,
        [MediaOwnerType.AiRequest] = true,
        [MediaOwnerType.Other] = true,
    };

    [Fact]
    public async Task What_becomes_of_a_file_is_decided_for_everything_it_can_be_uploaded_for()
    {
        Goes.Keys.Should().BeEquivalentTo(Enum.GetValues<MediaOwnerType>(),
            "a kind of owner nobody has decided about here is kept, and its files would outlive the member for good");

        using var host = new MediaErasureTestHost();
        var member = UserId.New();

        var files = Goes.Keys.ToDictionary(
            type => type,
            type => host.Asset(
                type is MediaOwnerType.Unassigned ? null : MediaOwner.Create(type, Guid.NewGuid()), uploader: member));

        host.Seed([.. files.Values]);

        await EraseAsync(host, member);

        using var check = host.NewContext();
        var left = await check.Set<MediaAsset>().IgnoreQueryFilters().Select(row => row.Id).ToListAsync();

        left.Should().BeEquivalentTo(files.Where(file => !Goes[file.Key]).Select(file => file.Value.Id));

        host.Storage.DeletedPrefixes.Should().BeEquivalentTo(
            files.Where(file => Goes[file.Key]).Select(file => file.Value.Location.Key.Prefix),
            "the stored file goes with the row, and only then");
    }

    /// <summary>
    /// An identity document that was never sent looks exactly like an upload nobody used, but for its kind. What an
    /// organisation proved itself with is claimed for it, and is told from its logo by the role. Trust has taken what a
    /// check names by the time this runs.
    /// </summary>
    [Fact]
    public async Task An_identity_document_no_check_names_goes_and_is_counted_as_one()
    {
        using var host = new MediaErasureTestHost();
        var member = UserId.New();
        var organisation = MediaOwner.Create(MediaOwnerType.Organization, Guid.NewGuid());
        var passport = host.Asset(uploader: member, kind: MediaKind.VerificationDocument, fileName: "Passport.png");
        var certificate = host.Asset(uploader: member, fileName: "Certificate.png");
        certificate.AttachTo(organisation, MediaReferenceRoles.VerificationEvidence).IsSuccess.Should().BeTrue();
        var logo = host.Asset(organisation, uploader: member, fileName: "Logo.png");
        host.Seed(passport, certificate, logo);

        var results = await EraseAsync(host, member);

        results.Should().ContainSingle(result => result.DataSet == "identity documents and selfies")
            .Which.Should().Be(new ErasureResult(
                "Media", "identity documents and selfies", ErasureOutcome.Deleted, 2));

        host.AssetRows().Should().Be(1, "the logo is the organisation's");
        host.Storage.DeletedPrefixes.Should().BeEquivalentTo(
            passport.Location.Key.Prefix, certificate.Location.Key.Prefix);
    }

    /// <summary>
    /// A collection is the order in which something shows its files, and belongs to that thing (23 Dec 2026). When the
    /// thing stays, so does the order, and only who made it goes.
    /// </summary>
    [Fact]
    public async Task What_becomes_of_a_collection_is_decided_for_everything_it_can_belong_to()
    {
        // As for the files, but for a listing or a home that is still there: its photographs are said to be kept until
        // the review ends, and so is their order.
        using var host = new MediaErasureTestHost();
        var member = UserId.New();
        var somebodyElse = UserId.New();
        var picture = host.Asset(MediaOwner.Create(MediaOwnerType.Provider, Guid.NewGuid()), uploader: somebodyElse);
        host.Seed(picture);

        var collections = Goes.Keys.ToDictionary(
            type => type,
            type =>
            {
                var owner = type is MediaOwnerType.Unassigned
                    ? MediaOwner.Create(MediaOwnerType.Unassigned, Guid.Empty)
                    : MediaOwner.Create(type, Guid.NewGuid());
                var made = MediaCollection.Create(MediaCollectionKind.Gallery, owner, member, "Our hall").Value;
                made.Add(picture.Id, "The door").IsSuccess.Should().BeTrue();

                return made;
            });
        var anothers = MediaCollection.Create(
            MediaCollectionKind.Gallery, MediaOwner.Create(MediaOwnerType.Provider, Guid.NewGuid()), somebodyElse).Value;

        host.Seed([.. collections.Values, anothers]);

        var results = await EraseAsync(host, member);

        results.Should().ContainSingle(result => result.DataSet == "collections of files you made")
            .Which.Should().Be(new ErasureResult(
                "Media", "collections of files you made", ErasureOutcome.Deleted, Goes.Values.Count(goes => goes)));

        var kept = results.Should()
            .ContainSingle(result => result.DataSet == "collections of files for what other people keep").Subject;
        (kept.Outcome, kept.RecordsAffected).Should().Be((ErasureOutcome.Anonymized, Goes.Values.Count(goes => !goes)));

        using (var check = host.NewContext())
        {
            var left = await check.Set<MediaCollection>().AsNoTracking().ToListAsync();

            left.Select(collection => collection.Id).Should().BeEquivalentTo(
                [.. collections.Where(made => !Goes[made.Key]).Select(made => made.Value.Id), anothers.Id]);
            left.Should().NotContain(collection => collection.CreatedByUser == member, "nothing says any more who made it");
            left.Single(collection => collection.Id == anothers.Id).CreatedByUser.Should().Be(somebodyElse);

            var business = left.Single(collection => collection.Id == collections[MediaOwnerType.Provider].Id);
            business.Name.Should().Be("Our hall");
            business.OrderedItems.Should().ContainSingle().Which.Caption.Should().Be("The door");
        }

        (await EraseAsync(host, member))
            .Should().ContainSingle(result => result.DataSet == "collections of files for what other people keep")
            .Which.Outcome.Should().Be(ErasureOutcome.NothingHeld, "a later run finds nothing left to clear");
    }

    [Fact]
    public async Task A_name_of_nothing_but_symbols_is_cleared_like_any_other()
    {
        using var host = new MediaErasureTestHost();
        var member = UserId.New();
        var photo = host.Asset(MediaOwner.Create(MediaOwnerType.Message, Guid.NewGuid()), uploader: member, fileName: "💍💍.png");
        host.Seed(photo);

        await EraseAsync(host, member);

        using (var check = host.NewContext())
        {
            var kept = await check.Set<MediaAsset>().SingleAsync();
            kept.FileName.Original.Should().Be("file.png");
            kept.HoldsUploadersWords.Should().BeFalse();
        }

        (await EraseAsync(host, member))
            .Should().ContainSingle(result => result.DataSet == "names and captions on files that are kept")
            .Which.Outcome.Should().Be(ErasureOutcome.NothingHeld, "the first run cleared it, and saved that it had");
    }

    [Fact]
    public async Task A_store_that_fails_halfway_leaves_every_row_for_the_next_run_and_the_words_are_gone_already()
    {
        using var host = new MediaErasureTestHost();
        var member = UserId.New();
        var first = host.Asset(uploader: member);
        var second = host.Asset(uploader: member);
        var kept = host.Asset(
            MediaOwner.Create(MediaOwnerType.Message, Guid.NewGuid()), uploader: member, fileName: "Ama and Kofi.png");
        host.Seed(first, second, kept);

        host.Storage.FailOnCall = 2;

        var erasing = () => EraseAsync(host, member);
        await erasing.Should().ThrowAsync<IOException>();

        host.AssetRows().Should().Be(3, "a row whose file may still be stored is the only record of where it is");

        using (var check = host.NewContext())
        {
            (await check.Set<MediaAsset>().SingleAsync(row => row.Id == kept.Id)).HoldsUploadersWords.Should().BeFalse();
        }

        host.Storage.FailOnCall = null;
        await EraseAsync(host, member);

        host.AssetRows().Should().Be(1, "the second run finished the job, and what other people keep stayed");
    }

    /// <summary>
    /// An upload that received parts and never became a file has no asset to say where they are. Its session is the
    /// only record of them, so it cannot be deleted while they are out of reach.
    /// </summary>
    [Fact]
    public async Task An_unfinished_uploads_parts_go_with_it_and_one_whose_parts_are_out_of_reach_is_kept()
    {
        using var host = new MediaErasureTestHost();
        var member = UserId.New();
        var unused = host.Asset(uploader: member);
        var unfinished = Unfinished(member, RecordingStorageProvider.ProviderName);
        var stranded = Unfinished(member, "retired-bucket");
        host.Seed(unused, unfinished, stranded);

        var erasing = () => EraseAsync(host, member);

        (await erasing.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("retired-bucket");
        host.Storage.DeletedPrefixes.Should().BeEmpty("no file is touched until every one can be");

        using (var context = host.NewContext())
        {
            context.Remove(await context.Set<UploadSession>().SingleAsync(row => row.Id == stranded.Id));
            await context.SaveChangesAsync();
        }

        await EraseAsync(host, member);

        host.Storage.DeletedPrefixes.Should().BeEquivalentTo(
            new[] { unused.Location.Key.Prefix, StorageKey.UploadPrefix(unfinished.Id.Value) });

        using var check = host.NewContext();
        (await check.Set<UploadSession>().CountAsync()).Should().Be(0);
    }

    private static async Task<IReadOnlyList<ErasureResult>> EraseAsync(MediaErasureTestHost host, UserId member)
    {
        using var context = host.NewContext();

        return await new MediaDataErasureProvider(
                context,
                host.Eraser(context),
                new AuditStampScrubber(context, new EfAtomicUpdateExecutor(context)),
                new ErasureReviews(new ErasureContext()))
            .EraseAsync(member.Value);
    }

    /// <summary>An upload of two parts, one of them received.</summary>
    private static UploadSession Unfinished(UserId member, string provider)
    {
        var now = DateTimeOffset.UtcNow;
        var part = ByteSize.FromMegabytes(5);

        var session = UploadSession.Start(
            member,
            MediaKind.Image,
            MediaContentType.Create("image/png"),
            SafeFileName.Create("Holiday in Accra.png"),
            ByteSize.FromMegabytes(9),
            declaredHash: null,
            provider,
            "box",
            now,
            chunkSize: part).Value;

        session.TotalChunks.Should().Be(2);
        session.ReceiveChunk(
                1, part, ContentHash.Compute(MediaErasureTestHost.Pixel), StorageKey.ForUploadPart(session.Id.Value, 1), now)
            .IsSuccess.Should().BeTrue();

        return session;
    }
}
