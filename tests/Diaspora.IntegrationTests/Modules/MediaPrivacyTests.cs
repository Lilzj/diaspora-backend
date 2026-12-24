using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Application.Abstractions;
using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Collections;
using Diaspora.Modules.Media.Domain.Enums;
using Diaspora.Modules.Media.Domain.Identifiers;
using Diaspora.Modules.Media.Domain.Processing;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Media.Extensibility.Storage;
using Diaspora.Operations.Privacy;
using Diaspora.Persistence;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Account erasure and data export reach the files a member uploaded — 22 Dec 2026, PR 5a.
/// <para>
/// What nobody else keeps goes, the stored file before the row. A photograph in somebody's conversation stays
/// there, without the name and the caption the member gave it. And only what they uploaded: a file that names them
/// and was uploaded by somebody else is somebody else's.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class MediaPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Media";
    private const string Root = "/api/v1/media";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "files attached to what other people keep", "files under review", "photos on marketplace and housing listings"
    ];

    public MediaPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Erasure_removes_what_nobody_else_keeps_and_leaves_the_rest_without_the_members_words()
    {
        var world = await SeedAsync();
        var member = UserId.From(world.Member.Id);

        var files = await StoredAsync([.. world.Gone, .. world.Kept]);
        var parts = await PartsAsync(world.Unfinished);
        (await ExistAsync([.. files.Values, .. parts])).Should().OnlyContain(exists => exists, "every file was stored");

        var preview = await Factory.PreviewModuleAsync(Module, world.Member.Id);

        preview.Outcome("uploads you never used or had deleted").Should().Be((ErasureOutcome.Deleted, 3),
            "one never used, one from a finished upload nobody used, and one they had deleted");
        preview.Outcome("profile pictures and covers").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("records of your uploads").Should().Be((ErasureOutcome.Deleted, 2), "one finished and one not");
        preview.Outcome("collections of files you made").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("access to files other people gave you").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("files attached to what other people keep").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("names and captions on files that are kept").Should().Be((ErasureOutcome.Anonymized, 2));
        preview.Outcome("files under review").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("identity documents and selfies").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("photos on marketplace and housing listings").Should().Be((ErasureOutcome.Retained, 2));

        preview.Should().OnlyContain(result => result.Outcome != ErasureOutcome.Retained
            || !string.IsNullOrWhiteSpace(result.Reason), "a retained set always says why");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, world.Member.Id));

        // The files are out of the store, the staged part of the unfinished upload with them; what stays is there.
        (await ExistAsync([.. world.Gone.Select(id => files[id]), .. parts])).Should().OnlyContain(exists => !exists);
        (await ExistAsync([.. world.Kept.Select(id => files[id])])).Should().OnlyContain(exists => exists);

        // And so are the rows, everything that named them included.
        var left = await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .Where(asset => asset.UploadedBy == member)
            .ToListAsync());
        left.Select(asset => asset.Id.Value).Should().BeEquivalentTo(world.Kept);

        var gone = world.Gone.Select(MediaId.From).ToList();
        (await Factory.ReadAsync(db => db.Set<ProcessingJob>().CountAsync(job => gone.Contains(job.MediaId)))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<UploadSession>().CountAsync(session => session.StartedBy == member))).Should().Be(0);
        (await Factory.ReadAsync(db => db.Set<MediaCollection>().CountAsync(collection => collection.CreatedByUser == member)))
            .Should().Be(0);

        // The photograph in the conversation says nothing of its own any more, and is still theirs to have sent.
        var photo = left.Single(asset => asset.Id.Value == world.Photo);
        photo.FileName.Original.Should().Be("file.png");
        photo.AltText.Should().BeNull();
        photo.Caption.Should().BeNull();
        photo.UploadedBy.Should().Be(member);
        photo.Owner.Type.Should().Be(MediaOwnerType.Message);

        var download = await world.Other.Client.GetAsync($"{Root}/{world.Photo}/content");
        download.StatusCode.Should().Be(HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        (await download.Content.ReadAsByteArrayAsync()).Should().Equal(OnePixelPng, "the person it was sent to still has it");

        // What a moderator is looking at is as it was.
        left.Single(asset => asset.Id.Value == world.Withheld).FileName.Original.Should().Be("withheld.png");
    }

    /// <summary>
    /// The gallery of something that other people keep is part of that thing, whoever made it (23 Dec 2026). It stays in
    /// the order they put it in and with the words under its pictures, and stops saying who that was.
    /// </summary>
    [Fact]
    public async Task A_collection_for_something_that_stays_only_forgets_who_made_it()
    {
        var member = await PersonAsync();
        var business = await new ListingPerson(member.Id, "Ama", member.Client)
            .PublishBusinessAsync(PublishedThingsTestDriver.UniqueWords());
        var pictures = new[] { await UploadAsync(member, "The door.png"), await UploadAsync(member, "The kitchen.png") };

        foreach (var picture in pictures)
        {
            await AttachAsync(member, picture, "provider", business);
        }

        var made = (await DataAsync(await member.Client.PostAsJsonAsync($"{Root}/collections", new
        {
            kind = "gallery", ownerType = "provider", ownerId = business, name = "Our kitchen", mediaIds = pictures
        }, JsonOptions))).GetProperty("collectionId").GetGuid();
        await Factory.DrainOutboxAsync();
        (await Factory.ExportModuleAsync(Module, member.Id)).Records("collections of files you made")
            .Should().ContainSingle().Which["name"].Should().Be("Our kitchen");

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("collections of files you made").Should().Be((ErasureOutcome.NothingHeld, 0));
        preview.Outcome("collections of files for what other people keep").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var kept = await Factory.ReadAsync(db => db.Set<MediaCollection>().AsNoTracking()
            .SingleAsync(collection => collection.Id == MediaCollectionId.From(made)));
        kept.Name.Should().Be("Our kitchen");
        kept.OrderedItems.Select(item => item.MediaId.Value).Should().Equal(pictures);
        kept.CreatedByUser.Should().Be(UserId.Empty);
        new[] { kept.CreatedBy, kept.ModifiedBy }.Should().OnlyContain(stamp =>
            stamp == null || !stamp.Contains(member.Id.ToString()), "the stamps on it named them as well");
        (await Factory.ExportModuleAsync(Module, member.Id)).Records("collections of files you made").Should().BeEmpty();
    }

    /// <summary>
    /// An owner is an identifier the uploader sent, which nothing checked. A file somebody else uploaded as this
    /// member's profile picture is that person's file; so is one they gave the member access to.
    /// </summary>
    [Fact]
    public async Task Somebody_elses_files_stay_theirs_even_the_one_that_names_the_member()
    {
        var world = await SeedAsync();

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        var named = await AssetAsync(world.NamesTheMember);
        named.Owner.Id.Should().Be(world.Member.Id);
        named.FileName.Original.Should().Be("not yours.png");
        (await ExistAsync([.. (await StoredAsync([world.NamesTheMember, world.SharedWithMember])).Values]))
            .Should().OnlyContain(exists => exists);

        var shared = await AssetAsync(world.SharedWithMember);
        shared.Grants.Should().ContainSingle("only the member's own access went").Which.GranteeId.Value.Should().NotBe(world.Member.Id);

        var collection = await Factory.ReadAsync(db => db.Set<MediaCollection>().AsNoTracking()
            .SingleAsync(row => row.CreatedByUser == UserId.From(world.Other.Id)));
        collection.Name.Should().Be("The hall on open day");
        collection.Items.Should().ContainSingle("it lost the placement of a file that no longer exists, and nothing else")
            .Which.MediaId.Value.Should().Be(world.SharedWithMember);
    }

    [Fact]
    public async Task A_second_run_holds_nothing_but_what_is_kept()
    {
        var world = await SeedAsync();

        await Factory.EraseModuleAsync(Module, world.Member.Id);

        var again = await Factory.EraseModuleAsync(Module, world.Member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();
        again.Where(result => KeptDataSets.Contains(result.DataSet))
            .Should().OnlyContain(result => result.Outcome == ErasureOutcome.Retained && result.Reason != null);
    }

    /// <summary>
    /// A photograph for a listing that is not there, or was never theirs, would have waited for a review that nobody
    /// holds (23 Dec 2026). When the account is gone through again it goes, and so does a file that was taken down and
    /// that nobody has to decide about any more.
    /// </summary>
    [Fact]
    public async Task What_waits_for_a_review_that_nobody_holds_goes_with_the_next_run()
    {
        var world = await SeedAsync();
        var files = await StoredAsync(world.Kept);
        await Factory.EraseModuleAsync(Module, world.Member.Id);

        var later = await Factory.EraseModuleAgainAsync(Module, world.Member.Id);

        later.Outcome("photos on marketplace and housing listings").Should().Be((ErasureOutcome.NothingHeld, 0));
        later.Outcome("files under review").Should().Be((ErasureOutcome.NothingHeld, 0));
        later.Outcome("uploads you never used or had deleted").Should().Be((ErasureOutcome.Deleted, 3));

        var left = await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .Where(asset => asset.UploadedBy == UserId.From(world.Member.Id))
            .Select(asset => asset.Id)
            .ToListAsync());
        left.Select(id => id.Value).Should().BeEquivalentTo(
            [world.Photo, world.Logo], "one is in somebody's conversation, and one on the page of an organisation");
        (await ExistAsync([.. world.Kept.Select(id => files[id])]))
            .Should().Equal(world.Kept.Select(id => id == world.Photo || id == world.Logo));
    }

    [Fact]
    public async Task Export_lists_what_they_uploaded_and_nothing_about_where_it_is_stored()
    {
        var world = await SeedAsync();

        var sections = await Factory.ExportModuleAsync(Module, world.Member.Id);

        var uploads = sections.Records("files you uploaded");
        uploads.Should().HaveCount(world.Gone.Count + world.Kept.Count, "the one they deleted is still held");

        var photo = uploads.Single(record => Equals(record["mediaId"], world.Photo));
        photo["fileName"].Should().Be("Me on Rye Lane.png");
        photo["description"].Should().Be("Ama outside her house");
        photo["caption"].Should().Be("Moving in");
        photo["kind"].Should().Be("Image");
        photo["contentType"].Should().Be("image/png");
        photo["sizeBytes"].Should().Be((long)OnePixelPng.Length);
        photo["usedFor"].Should().Be("Message");
        photo["width"].Should().Be(1);
        photo["content"].Should().Be($"/api/v1/media/{world.Photo}/content");

        uploads.Single(record => Equals(record["mediaId"], world.Avatar))["usedForId"].Should().Be(world.Member.Id);

        sections.Records("records of your uploads").Select(record => record["fileName"])
            .Should().BeEquivalentTo(["Finished.png", "Holiday in Accra.png"]);
        sections.Records("collections of files you made").Should().ContainSingle().Which["name"].Should().Be("Our hall");
        sections.Records("access to files other people gave you").Should().ContainSingle()
            .Which["mediaId"].Should().Be(world.SharedWithMember);

        // The files' whereabouts, fingerprints and scans are named and withheld; nobody else is in it.
        sections.Where(section => section.WithheldReason != null).Select(section => section.DataSet)
            .Should().Equal("where your files are stored, and their fingerprints", "security checks on your files");

        var stored = await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .Where(asset => asset.UploadedBy == UserId.From(world.Member.Id))
            .ToListAsync());

        sections.AllValues().Should().NotContain(value =>
            value.Contains(world.Other.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || stored.Any(asset => value.Contains(asset.Hash.Value, StringComparison.OrdinalIgnoreCase)
                || value.Contains(asset.Location.Key.Value, StringComparison.OrdinalIgnoreCase)));

        sections.AllKeys().Should().NotContain(key =>
            key.Contains("hash", StringComparison.OrdinalIgnoreCase)
            || key.Contains("storage", StringComparison.OrdinalIgnoreCase)
            || key.Contains("scan", StringComparison.OrdinalIgnoreCase)
            || key.Contains("threat", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reason", StringComparison.OrdinalIgnoreCase)
            || key.Contains("grantedBy", StringComparison.OrdinalIgnoreCase));

        (await Factory.ExportAccountAsync(world.Member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// The platform's own erasure. Media runs after the modules that hold what the files are attached to: a post's
    /// photograph has gone with the post by then, and what is left is somebody's to keep. Nothing the erasure raises
    /// brings a file back, because nothing in the module answers an event.
    /// </summary>
    [Fact]
    public async Task The_whole_erasure_takes_an_unused_upload_and_a_posts_photo_and_leaves_the_one_in_a_message()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();

        var unused = await UploadAsync(member, "Never used.png");
        var posted = await UploadAsync(member, "Market day.png");
        await DataAsync(await member.Client.PostAsJsonAsync("/api/v1/community/posts", new
        {
            body = "The market is open until six.",
            category = "Traffic",
            urgency = "Normal",
            publish = true,
            attachments = new[] { new { kind = "image", mediaId = posted } }
        }, JsonOptions));
        var sent = await UploadAsync(member, "Me on Rye Lane.png");
        await SendPhotoAsync(member, other, sent);
        await Factory.DrainOutboxAsync();

        var files = await StoredAsync([unused, posted, sent]);

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        AccountErasureReceipt receipt;

        using (var scope = Factory.Services.CreateScope())
        {
            // The platform's own, which this host keeps behind the one the rest of the suite deletes accounts with.
            receipt = await scope.ServiceProvider.GetRequiredService<AccountErasureService>().EraseAsync(member.Id);
            await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
        }

        receipt.Failures.Should().Equal(["Identity"], "everything else ran, and Identity needs a PostgreSQL sequence");
        receipt.ModulesWithoutErasureProvider.Should().NotContain(Module);

        var media = receipt.Results.Where(result => result.Module == Module).ToList();
        media.Outcome("uploads you never used or had deleted").Should().Be((ErasureOutcome.Deleted, 1));
        media.Outcome("files attached to what other people keep").Should().Be((ErasureOutcome.Retained, 1),
            "the post took its photograph with it before Media was asked");

        (await ExistAsync([files[unused], files[posted]])).Should().OnlyContain(exists => !exists);
        (await ExistAsync([files[sent]])).Should().Equal(true);

        await Factory.DrainOutboxAsync();

        (await Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
                .Where(asset => asset.UploadedBy == UserId.From(member.Id))
                .Select(asset => asset.Id)
                .ToListAsync()))
            .Should().Equal(MediaId.From(sent));

        typeof(MediaModule).Assembly.GetTypes().Where(AnswersAnEvent).Should().BeEmpty(
            "a consumer here would have to ask IErasedMemberCheck before it wrote about anybody");
    }

    private static bool AnswersAnEvent(Type type)
    {
        for (var ancestor = type.BaseType; ancestor is not null; ancestor = ancestor.BaseType)
        {
            if (ancestor.IsGenericType && ancestor.GetGenericTypeDefinition() == typeof(IntegrationEventHandler<>))
            {
                return true;
            }
        }

        return false;
    }

    // ── Seeding ─────────────────────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, HttpClient Client);

    private sealed record World(
        Person Member,
        Person Other,
        Guid Avatar,
        Guid Photo,
        Guid Logo,
        Guid Withheld,
        Guid Unfinished,
        IReadOnlyList<Guid> Gone,
        IReadOnlyList<Guid> Kept,
        Guid NamesTheMember,
        Guid SharedWithMember);

    /// <summary>
    /// A member with one file in each state a file can be in, and another whose files name them, are shared with
    /// them, and sit beside theirs in a collection.
    /// </summary>
    private async Task<World> SeedAsync()
    {
        var member = await PersonAsync();
        var other = await PersonAsync();
        var organisation = Guid.NewGuid();

        // Never used; used and deleted; and one that came through an upload session and was never used either.
        var unused = await UploadAsync(member, "Birth certificate.png");
        var deleted = await UploadAsync(member, "Deleted.png");
        await DataAsync(await member.Client.DeleteAsync($"{Root}/{deleted}"));
        var finished = await UploadInPartsAsync(member, "Finished.png", OnePixelPng, complete: true);

        var avatar = await UploadAsync(member, "Ama Mensah.png");
        await DataAsync(await member.Client.PutAsJsonAsync("/api/v1/auth/profile/avatar", new { mediaId = avatar }, JsonOptions));

        // An unfinished upload: the first of two parts is in the store, and nothing else.
        var large = new byte[9 * 1024 * 1024];
        OnePixelPng.AsSpan(0, 8).CopyTo(large);
        var unfinished = await UploadInPartsAsync(member, "Holiday in Accra.png", large, complete: false);

        // Attached to what somebody else keeps.
        var photo = await UploadAsync(member, "Me on Rye Lane.png");
        await DataAsync(await member.Client.PatchAsJsonAsync(
            $"{Root}/{photo}", new { altText = "Ama outside her house", caption = "Moving in" }, JsonOptions));
        await SendPhotoAsync(member, other, photo);
        var logo = await UploadAsync(member, "logo.png");
        await AttachAsync(member, logo, "organization", organisation);

        // Uploaded for an identity check that was never sent.
        var passport = await UploadAsync(member, "Passport.png", kind: "verificationDocument");

        // Another module's to erase.
        var home = await UploadAsync(member, "Kitchen.png");
        await AttachAsync(member, home, "housingListing", Guid.NewGuid());
        var lamp = await UploadAsync(member, "Lamp.png");
        await AttachAsync(member, lamp, "marketplaceListing", Guid.NewGuid());

        // Taken down by a moderator.
        var withheld = await UploadAsync(member, "withheld.png");
        await WithholdAsync(withheld);

        var collection = (await DataAsync(await member.Client.PostAsJsonAsync($"{Root}/collections", new
        {
            kind = "gallery",
            ownerType = "userProfile",
            ownerId = member.Id,
            name = "Our hall",
            mediaIds = new[] { logo }
        }, JsonOptions))).GetProperty("collectionId").GetGuid();
        await DataAsync(await member.Client.PostAsJsonAsync(
            $"{Root}/collections/{collection}/items", new { mediaId = unused, caption = "The door" }, JsonOptions));

        // The other member's: one that claims to be this member's profile picture, and one shared with them.
        var named = await UploadAsync(other, "not yours.png");
        await AttachAsync(other, named, "userProfile", member.Id);
        var shared = await UploadAsync(other, "Shared.png");
        await WithAssetAsync(shared, asset =>
        {
            var by = UserId.From(other.Id);
            asset.Grant(UserId.From(member.Id), MediaAccessLevel.Read, null, by).IsSuccess.Should().BeTrue();
            asset.Grant(UserId.New(), MediaAccessLevel.Read, null, by).IsSuccess.Should().BeTrue();
        });

        // The member let them use one of theirs, which is how it comes to sit in their collection.
        await WithAssetAsync(unused, asset => asset
            .Grant(UserId.From(other.Id), MediaAccessLevel.Manage, null, UserId.From(member.Id)).IsSuccess.Should().BeTrue());
        await DataAsync(await other.Client.PostAsJsonAsync($"{Root}/collections", new
        {
            kind = "gallery",
            ownerType = "userProfile",
            ownerId = other.Id,
            name = "The hall on open day",
            mediaIds = new[] { shared, unused }
        }, JsonOptions));

        await Factory.DrainOutboxAsync();

        return new World(
            member, other, avatar, photo, logo, withheld, unfinished,
            [unused, deleted, finished, avatar, passport],
            [photo, logo, home, lamp, withheld],
            named, shared);
    }

    private async Task<Person> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.Tokens.AccessToken);

        return new Person(auth.User.Id, client);
    }

    private static async Task<Guid> UploadAsync(Person person, string fileName, string kind = "image")
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", fileName);
        form.Add(new StringContent(kind), "kind");

        return (await DataAsync(await person.Client.PostAsync($"{Root}/uploads/direct", form))).GetProperty("mediaId").GetGuid();
    }

    /// <summary>
    /// Uploads through a session, the first part only when it is not to be completed. Returns the file's identifier
    /// when it was, and the session's when it was not.
    /// </summary>
    private static async Task<Guid> UploadInPartsAsync(Person person, string fileName, byte[] bytes, bool complete)
    {
        var session = await DataAsync(await person.Client.PostAsJsonAsync($"{Root}/uploads", new
        {
            kind = "image",
            contentType = "image/png",
            fileName,
            sizeBytes = bytes.Length
        }, JsonOptions));

        var id = session.GetProperty("sessionId").GetGuid();
        var first = (int)Math.Min(bytes.Length, session.GetProperty("chunkSizeBytes").GetInt64());

        using var part = new ByteArrayContent(bytes, 0, first);
        await DataAsync(await person.Client.PutAsync($"{Root}/uploads/{id}/chunks/1", part));

        return complete
            ? (await DataAsync(await person.Client.PostAsync($"{Root}/uploads/{id}/complete", content: null)))
                .GetProperty("media").GetProperty("mediaId").GetGuid()
            : id;
    }

    /// <summary>
    /// Puts a file of theirs on something, as the module that holds the thing does. A client may name only what it may
    /// change, and some of these are made up.
    /// </summary>
    private Task AttachAsync(Person person, Guid mediaId, string ownerType, Guid ownerId) =>
        WithAssetAsync(mediaId, asset =>
        {
            asset.UploadedBy.Should().Be(UserId.From(person.Id));
            asset.AttachTo(MediaOwner.Create(Enum.Parse<MediaOwnerType>(ownerType, ignoreCase: true), ownerId), "gallery")
                .IsSuccess.Should().BeTrue();
        });

    private static async Task SendPhotoAsync(Person from, Person to, Guid mediaId)
    {
        var conversation = (await DataAsync(await from.Client.PostAsJsonAsync("/api/v1/conversations", new
        {
            recipientId = to.Id,
            context = new { type = "MarketplaceListing", entityId = Guid.NewGuid().ToString("D"), entityTitle = "A lamp" }
        }, JsonOptions))).GetProperty("conversationId").GetGuid();

        await DataAsync(await from.Client.PostAsJsonAsync($"/api/v1/conversations/{conversation}/messages", new
        {
            type = "image",
            attachment = new
            {
                attachmentId = Guid.NewGuid(),
                type = "image",
                mediaAssetId = mediaId,
                mimeType = "image/png",
                sizeBytes = OnePixelPng.Length,
                width = 1,
                height = 1
            }
        }, JsonOptions));
    }

    /// <summary>A moderator's decision, as Trust's moderation carries one out on a file.</summary>
    private async Task WithholdAsync(Guid mediaId)
    {
        using var scope = Factory.Services.CreateScope();

        var target = scope.ServiceProvider.GetServices<IModerationTarget>()
            .Single(candidate => candidate.ContentType == ModerationContentTypes.Media);

        (await target.ApplyAsync(
                mediaId,
                ModerationOutcome.HidePendingReview,
                new ModerationActor(Guid.NewGuid(), Guid.NewGuid(), default, "Reported by two members.")))
            .IsSuccess.Should().BeTrue();

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private async Task WithAssetAsync(Guid mediaId, Action<MediaAsset> change)
    {
        using var scope = Factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        change(await db.Set<MediaAsset>().SingleAsync(asset => asset.Id == MediaId.From(mediaId)));

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    private Task<MediaAsset> AssetAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(asset => asset.Id == MediaId.From(id)));

    // ── The store ───────────────────────────────────────────────────────────────────────────

    private sealed record Stored(string Provider, string Container, StorageKey Key);

    /// <summary>Where each file is, read before the rows that say so are gone.</summary>
    private Task<Dictionary<Guid, Stored>> StoredAsync(IReadOnlyList<Guid> ids)
    {
        var wanted = ids.Select(MediaId.From).ToList();

        return Factory.ReadAsync(async db => (await db.Set<MediaAsset>().IgnoreQueryFilters().AsNoTracking()
                .Where(asset => wanted.Contains(asset.Id))
                .ToListAsync())
            .ToDictionary(
                asset => asset.Id.Value,
                asset => new Stored(asset.Location.Provider, asset.Location.Container, asset.Location.Key)));
    }

    /// <summary>The staged parts of an upload that never finished.</summary>
    private Task<List<Stored>> PartsAsync(Guid sessionId) =>
        Factory.ReadAsync(async db =>
        {
            var session = await db.Set<UploadSession>().AsNoTracking()
                .SingleAsync(row => row.Id == Diaspora.Modules.Media.Domain.Identifiers.UploadSessionId.From(sessionId));

            return session.Chunks
                .Select(chunk => new Stored(session.StorageProvider, session.StorageContainer, chunk.Key))
                .ToList();
        });

    private async Task<List<bool>> ExistAsync(IReadOnlyList<Stored> files)
    {
        var registry = Factory.Services.GetRequiredService<StorageProviderRegistry>();
        var exist = new List<bool>();

        foreach (var file in files)
        {
            exist.Add(await registry.Resolve(file.Provider).Value.ExistsAsync(file.Container, file.Key));
        }

        return exist;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        if (body.Length == 0)
        {
            return default;
        }

        using var document = JsonDocument.Parse(body);

        return document.RootElement.TryGetProperty("data", out var data) ? data.Clone() : default;
    }
}
