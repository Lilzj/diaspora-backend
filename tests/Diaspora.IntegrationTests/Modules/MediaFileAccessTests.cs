using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.Contracts.Providers.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media;
using Diaspora.Modules.Media.Domain.Assets;
using Diaspora.Modules.Media.Domain.Uploads;
using Diaspora.Modules.Media.Domain.ValueObjects;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using FluentAssertions.Execution;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// One file by itself: who is told of it, who is told why it does not open, and who says what it belongs to
/// (23 Dec 2026).
/// <para>
/// <b>A refusal is compared with the answer for something that does not exist</b>, by its status, its code and its
/// words, as <see cref="MediaCollectionAccessTests"/> does for collections. The two have to be the same answer, so that
/// being refused says nothing about what somebody else has.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class MediaFileAccessTests : PooledIdentityTestBase
{
    private const string Media = "/api/v1/media";
    private const string Providers = "/api/v1/providers";
    private const string Posts = "/api/v1/community/posts";
    private const string Life = "/api/v1/community-life";
    private const string Guides = "/api/v1/guides";
    private const string Employers = "/api/v1/jobs/employers";

    // What became of a file once it was uploaded.
    private const string Ready = "ready";
    private const string NotCleared = "not cleared by a scanner";
    private const string Withheld = "withheld by a moderator";
    private const string Flagged = "flagged by a scanner";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    public MediaFileAccessTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── The record of a file that was withheld ──────────────────────────────────────────────

    /// <summary>
    /// What a file is called and what was written under it are withheld with its picture. The page it was put on stays,
    /// and shows the others.
    /// </summary>
    [Theory]
    [InlineData(Withheld)]
    [InlineData(Flagged)]
    public async Task The_record_of_a_withheld_file_is_for_staff(string state)
    {
        var owner = await PersonAsync();
        var visitor = await PersonAsync();
        var staff = await ModeratorAsync();
        var business = await BusinessAsync(owner, open: true);

        // Of its own contents, so that nothing else is found by them.
        byte[] picture = [.. OnePixelPng, .. Guid.NewGuid().ToByteArray()];
        var file = await MediaIdAsync(await SendAsync(owner, picture));
        var other = await owner.PictureAsync();
        await PutOnPageAsync(owner, business, file);
        await PutOnPageAsync(owner, business, other);

        var collection = (await DataAsync(await owner.PostAsync($"{Media}/collections", new
        {
            kind = "gallery", ownerType = "provider", ownerId = business, name = "The front room", mediaIds = new[] { file, other }
        }))).GetProperty("collectionId").GetGuid();

        string[] everywhere = ["by itself", "by its contents", "in the collection"];

        foreach (var person in new[] { owner, visitor, staff })
        {
            (await WhereItShowsAsync(person, file, picture, collection)).Should().Equal(everywhere);
        }

        await BecomesAsync(file, state);

        using var _ = new AssertionScope();

        foreach (var person in new[] { owner, visitor })
        {
            (await WhereItShowsAsync(person, file, picture, collection)).Should().BeEmpty();
            await ShouldNotExistForThemAsync(id => person.Client.GetAsync($"{Media}/{id}"), file);
        }

        (await WhereItShowsAsync(staff, file, picture, collection)).Should().Equal(everywhere);

        // Its uploader reads what became of it in their own library, which lists what they uploaded.
        (await DataAsync(await owner.Client.GetAsync(Media))).GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("mediaId").GetGuid() == file)
            .GetProperty("status").GetString().Should().Be("quarantined");
    }

    // ── What a file belongs to ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(MediaOwnerType.Provider)]
    [InlineData(MediaOwnerType.HousingListing)]
    [InlineData(MediaOwnerType.MarketplaceListing)]
    [InlineData(MediaOwnerType.UserProfile)]
    public async Task Whoever_may_change_a_thing_puts_a_file_on_it_and_a_stranger_does_not(MediaOwnerType kind)
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var thing = await ThingAsync(owner, kind);

        var attached = await owner.PictureAsync();
        await DataAsync(await AttachAsync(owner, attached, kind, thing));
        var sent = await MediaIdAsync(await SendAsync(owner, OnePixelPng, kind, thing));
        await DataAsync(await StartAsync(owner, kind, thing));

        (await Factory.HolderAsync(attached)).Should().Be((kind, thing));
        (await Factory.HolderAsync(sent)).Should().Be((kind, thing));

        var theirs = await stranger.PictureAsync();

        await ShouldNotTellAsync(id => AttachAsync(stranger, theirs, kind, id), thing, NoSuchOwner);
        await ShouldNotTellAsync(id => SendAsync(stranger, OnePixelPng, kind, id), thing, NoSuchOwner);
        await ShouldNotTellAsync(id => StartAsync(stranger, kind, id), thing, NoSuchOwner);

        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await SavedForAsync(stranger)).Should().Be((1, 0), "they have the file they had, and no upload was begun");
    }

    /// <summary>
    /// Every kind of thing there is, those of modules that say nothing of who may change them included: until a module
    /// says so, a client puts no file on what it holds.
    /// </summary>
    [Fact]
    public async Task Nobody_puts_a_file_on_what_nobody_says_they_may_change()
    {
        var person = await PersonAsync();
        var file = await person.PictureAsync();

        using var _ = new AssertionScope();

        foreach (var kind in Enum.GetValues<MediaOwnerType>().Where(kind => kind is not MediaOwnerType.Unassigned))
        {
            foreach (var answer in new[]
                     {
                         await AttachAsync(person, file, kind, Guid.NewGuid()),
                         await SendAsync(person, OnePixelPng, kind, Guid.NewGuid()),
                         await StartAsync(person, kind, Guid.NewGuid())
                     })
            {
                (await Refusal.ReadAsync(answer)).Should().Be(NoSuchOwner, $"{kind} says nothing of them");
            }
        }

        (await Factory.HolderAsync(file)).Should().BeNull();
        (await SavedForAsync(person)).Should().Be((1, 0), "they have the file they had, and no upload was begun");
    }

    /// <summary>
    /// The module that holds a thing asks who may change it before it claims a file for it, and most tell Media nothing
    /// of it. If Media asked again, every one of these pictures would be refused, and deleted two days later.
    /// </summary>
    [Fact]
    public async Task A_module_goes_on_claiming_the_files_of_what_it_holds()
    {
        var member = await PersonAsync();
        var held = new Dictionary<Guid, (MediaOwnerType Kind, Guid Id)>();
        var post = Guid.Empty;

        await HoldsAsync(MediaOwnerType.CommunityUpdate, async picture => post = await IdAsync("postId", await member.PostAsync(
            Posts,
            new
            {
                body = "The market is open until six.", category = "Traffic", urgency = "Normal", publish = true,
                attachments = new[] { new { kind = "image", mediaId = picture } }
            })));

        await HoldsAsync(MediaOwnerType.Comment, async picture => await IdAsync("commentId", await member.PostAsync(
            $"{Posts}/{post}/comments", new { body = "It looks like this.", attachmentMediaId = picture })));

        await HoldsAsync(MediaOwnerType.Event, async picture =>
        {
            var starts = DateTimeOffset.UtcNow.AddDays(14);

            return await IdAsync("eventId", await member.PostAsync($"{Life}/events", new
            {
                title = "Supper", summary = "An evening for everybody.", categoryKey = "community-meeting",
                startsAt = starts, endsAt = starts.AddHours(3), countryCode = "GB", cityName = "London",
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" }, requiresRsvp = true,
                media = new[] { new { mediaId = picture, role = "Cover" } }
            }));
        });

        await HoldsAsync(MediaOwnerType.Organization, async picture => await IdAsync("organizationId", await member.PostAsync(
            $"{Life}/organizations",
            new
            {
                name = $"Test Association {Guid.NewGuid():N}", summary = "A body created by the integration suite.",
                organizationTypeKey = "cultural-association", countryCode = "GB", cityName = "London",
                mission = "To look after each other.", membershipPolicy = "Open",
                media = new[] { new { mediaId = picture, role = "Cover" } }
            })));

        await HoldsAsync(MediaOwnerType.Guide, async picture =>
        {
            var guide = await IdAsync("guideId", await member.PostAsync(
                Guides, new { title = "Renewing a passport", categoryKey = "immigration", language = "en", countryCode = "NG" }));
            await DataAsync(await member.PostAsync($"{Guides}/{guide}/media", new { mediaId = picture, role = "Hero" }));

            return guide;
        });

        await HoldsAsync(MediaOwnerType.Job, async picture =>
        {
            var name = $"Ama and Daughters {Guid.NewGuid():N}";
            var employer = await IdAsync("employerId", await member.PostAsync(
                Employers, new { displayName = name, organizationType = "Healthcare", countryCode = "DE" }));
            await DataAsync(await member.Client.PutAsJsonAsync(
                $"{Employers}/{employer}",
                new { displayName = name, organizationType = "Healthcare", countryCode = "DE", logoMediaId = picture },
                JsonOptions));

            return employer;
        });

        await Factory.DrainOutboxAsync();

        using var _ = new AssertionScope();

        foreach (var (picture, holder) in held)
        {
            (await Factory.HolderAsync(picture)).Should().Be(holder, $"that is the {holder.Kind} it was put on");
        }

        async Task HoldsAsync(MediaOwnerType kind, Func<Guid, Task<Guid>> make)
        {
            var picture = await member.PictureAsync();
            held[picture] = (kind, await make(picture));
        }

        static async Task<Guid> IdAsync(string name, HttpResponseMessage made) =>
            (await DataAsync(made)).GetProperty(name).GetGuid();
    }

    /// <summary>
    /// What the app does with the pictures of a business: it sends each one with the name of the draft on it, and then
    /// puts it on the page.
    /// </summary>
    [Fact]
    public async Task A_business_gets_the_pictures_that_were_sent_for_it()
    {
        var owner = await PersonAsync();
        var business = await BusinessAsync(owner);

        foreach (var role in new[] { "cover", "gallery" })
        {
            var picture = await MediaIdAsync(await SendAsync(owner, OnePixelPng, MediaOwnerType.Provider, business, role));
            await PutOnPageAsync(owner, business, picture, role);

            (await Factory.HolderAsync(picture)).Should().Be((MediaOwnerType.Provider, business));
        }
    }

    /// <summary>
    /// An upload in parts may take a day, and somebody can leave a business in less. Its parts wait out the day, for
    /// whoever comes back.
    /// </summary>
    [Fact]
    public async Task An_upload_in_parts_is_finished_for_what_they_may_still_change()
    {
        var owner = await PersonAsync();
        var editor = await PersonAsync();
        var business = await BusinessAsync(owner);

        await JoinsAsync();
        var upload = await SendInPartsAsync(editor, MediaOwnerType.Provider, business);
        await ChangeTeamAsync(business, team => team.RemoveMember(UserId.From(editor.Id), UserId.From(owner.Id)).IsSuccess);

        (await Refusal.ReadAsync(await FinishAsync(editor, upload))).Should().Be(NoSuchOwner);
        (await SavedForAsync(editor)).Should().Be((0, 1), "no file was made of the parts");

        await JoinsAsync();
        var finished = (await DataAsync(await FinishAsync(editor, upload))).GetProperty("media").GetProperty("mediaId").GetGuid();
        (await Factory.HolderAsync(finished)).Should().Be((MediaOwnerType.Provider, business));

        Task JoinsAsync() => ChangeTeamAsync(business, team => team.AddMember(
            ProviderMembershipId.New(), UserId.From(editor.Id), ProviderRole.Editor, DateTimeOffset.UtcNow, UserId.From(owner.Id))
            .IsSuccess);
    }

    // ── What people are told ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Ready)]
    [InlineData(NotCleared)]
    [InlineData(Withheld)]
    public async Task Somebody_elses_file_gets_the_answer_that_none_at_all_gets(string state)
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var signedOut = Factory.CreateClient();
        var file = await owner.PictureAsync();
        await BecomesAsync(file, state);

        using var _ = new AssertionScope();

        foreach (var client in new[] { stranger.Client, signedOut })
        {
            await ShouldNotExistForThemAsync(id => client.GetAsync($"{Media}/{id}/content"), file);
            await ShouldNotExistForThemAsync(id => client.GetAsync($"{Media}/{id}/variants/medium"), file);
            await ShouldNotTellAsync(id => client.GetAsync($"{Media}/{id}/content?{UnsignedLink}"), file, NotALink);
        }

        await ShouldNotExistForThemAsync(id => stranger.Client.GetAsync($"{Media}/{id}"), file);
        await ShouldNotExistForThemAsync(id => stranger.Client.GetAsync($"{Media}/{id}/processing"), file);
        await ShouldNotExistForThemAsync(id => stranger.PostAsync($"{Media}/{id}/signed-url", new { }), file);
        await ShouldNotExistForThemAsync(id => stranger.PostAsync($"{Media}/{id}/variants", new { variant = "medium" }), file);
        await ShouldNotExistForThemAsync(
            id => stranger.Client.PatchAsJsonAsync($"{Media}/{id}", new { caption = "Not theirs to write" }, JsonOptions), file);
        await ShouldNotExistForThemAsync(id => AttachAsync(stranger, id, MediaOwnerType.UserProfile, stranger.Id), file);
        await ShouldNotExistForThemAsync(id => stranger.Client.DeleteAsync($"{Media}/{id}"), file);

        (await Factory.UploadedAsync(file)).Should().BeEquivalentTo(new { Caption = (string?)null, IsDeleted = false });
        (await Factory.HolderAsync(file)).Should().BeNull();
    }

    /// <summary>
    /// A link says when it ends. One that says no date at all was never one of ours, and is refused as any other that is
    /// not.
    /// </summary>
    [Fact]
    public async Task A_link_that_ends_on_no_date_is_not_one_of_ours()
    {
        var owner = await PersonAsync();
        var file = await owner.PictureAsync();
        var signedOut = Factory.CreateClient();

        using var _ = new AssertionScope();

        foreach (var end in new[] { "99999999999999", "-99999999999999", "tomorrow", string.Empty })
        {
            await ShouldNotTellAsync(id => signedOut.GetAsync($"{Media}/{id}/content?{LinkThatEnds(end)}"), file, NotALink);
        }
    }

    /// <summary>
    /// Whoever may see the page a picture is on hears that it is not ready yet, and can wait for it. That it was
    /// withheld is between its uploader and staff.
    /// </summary>
    [Fact]
    public async Task Why_a_file_does_not_open_is_for_whoever_knows_of_it()
    {
        var owner = await PersonAsync();
        var visitor = await PersonAsync();
        var staff = await ModeratorAsync();
        var business = await BusinessAsync(owner, open: true);
        var picture = await owner.PictureAsync();
        await PutOnPageAsync(owner, business, picture);

        (await AnswersAsync(owner, visitor, staff)).Should().Equal("OK", "OK", "OK");

        await BecomesAsync(picture, NotCleared);
        (await AnswersAsync(owner, visitor, staff))
            .Should().Equal("OK", MediaErrorCodes.AssetNotReady, MediaErrorCodes.AssetNotReady);

        await BecomesAsync(picture, Withheld);
        (await AnswersAsync(owner, visitor, staff))
            .Should().Equal(MediaErrorCodes.AssetQuarantined, MediaErrorCodes.AssetNotFound, MediaErrorCodes.AssetQuarantined);
        await ShouldNotExistForThemAsync(id => visitor.Client.GetAsync($"{Media}/{id}/content"), picture);

        async Task<List<string>> AnswersAsync(params ListingPerson[] people)
        {
            var answers = new List<string>();

            foreach (var person in people)
            {
                answers.Add(await AnswerAsync(await person.Client.GetAsync($"{Media}/{picture}/content")));
            }

            return answers;
        }
    }

    /// <summary>
    /// Whoever holds a link sees the file, and nothing of what became of it since: a file that was withheld is as gone
    /// for them as one that was deleted. One that only waits for a scanner will open, so they can wait for it.
    /// </summary>
    [Fact]
    public async Task A_link_says_nothing_of_what_became_of_a_file()
    {
        var owner = await PersonAsync();
        var stranger = await PersonAsync();
        var staff = await ModeratorAsync();
        var signedOut = Factory.CreateClient();

        using var _ = new AssertionScope();

        foreach (var (state, told, reason) in new[]
                 {
                     (Ready, "OK", "OK"),
                     (NotCleared, MediaErrorCodes.AssetNotReady, MediaErrorCodes.AssetNotReady),
                     (Withheld, MediaErrorCodes.AssetNotFound, MediaErrorCodes.AssetQuarantined),
                     (Flagged, MediaErrorCodes.AssetNotFound, MediaErrorCodes.AssetQuarantined)
                 })
        {
            var file = await owner.PictureAsync();
            var link = (await DataAsync(await owner.PostAsync($"{Media}/{file}/signed-url", new { }))).GetProperty("url").GetString();
            await BecomesAsync(file, state);

            foreach (var (client, expected) in new[]
                     {
                         (signedOut, told), (stranger.Client, told), (owner.Client, reason), (staff.Client, reason)
                     })
            {
                (await AnswerAsync(await client.GetAsync(link))).Should().Be(expected, $"that is for them to know of a file {state}");
            }

            if (told is MediaErrorCodes.AssetNotFound)
            {
                var withheld = await Refusal.ReadAsync(await signedOut.GetAsync(link));
                await DataAsync(await owner.Client.DeleteAsync($"{Media}/{file}"));
                withheld.Should().Be(NoSuchFile).And.Be(await Refusal.ReadAsync(await signedOut.GetAsync(link)));
            }
        }
    }

    private static async Task<string> AnswerAsync(HttpResponseMessage response) =>
        response.IsSuccessStatusCode ? "OK" : (await Refusal.ReadAsync(response)).Code ?? "no code";

    private static readonly Refusal NoSuchFile =
        new(HttpStatusCode.NotFound, MediaErrorCodes.AssetNotFound, "That file does not exist.");

    private static readonly Refusal NoSuchOwner =
        new(HttpStatusCode.BadRequest, MediaErrorCodes.ReferenceOwnerInvalid, "That is not a valid owner for a file.");

    private static readonly Refusal NotALink =
        new(HttpStatusCode.Forbidden, MediaErrorCodes.SignedUrlInvalid, "That link is not valid.");

    /// <summary>The question that a link asks, with a signature that this platform never gave.</summary>
    private static string UnsignedLink =>
        LinkThatEnds($"{DateTimeOffset.UtcNow.AddMinutes(10).ToUnixTimeSeconds()}");

    private static string LinkThatEnds(string end) => $"v=original&exp={end}&sig=bm90LXNpZ25lZA";

    private static Task ShouldNotExistForThemAsync(Func<Guid, Task<HttpResponseMessage>> ask, Guid somebodyElses) =>
        ShouldNotTellAsync(ask, somebodyElses, NoSuchFile);

    /// <summary>What they ask of somebody else's gets the answer that an identifier of nothing gets.</summary>
    private static async Task ShouldNotTellAsync(
        Func<Guid, Task<HttpResponseMessage>> ask, Guid somebodyElses, Refusal expected)
    {
        (await Refusal.ReadAsync(await ask(Guid.NewGuid()))).Should().Be(expected);
        (await Refusal.ReadAsync(await ask(somebodyElses))).Should().Be(expected);
    }

    // ── The routes ──────────────────────────────────────────────────────────────────────────

    private static Task<HttpResponseMessage> AttachAsync(ListingPerson person, Guid mediaId, MediaOwnerType kind, Guid id) =>
        person.PostAsync($"{Media}/attachments", new { mediaId, ownerType = kind.ToString(), ownerId = id, role = "gallery" });

    /// <summary>Opens an upload that is sent in parts, for something.</summary>
    private static Task<HttpResponseMessage> StartAsync(ListingPerson person, MediaOwnerType kind, Guid id) =>
        person.PostAsync($"{Media}/uploads", new
        {
            kind = "image", contentType = "image/png", fileName = "front.png", sizeBytes = OnePixelPng.Length,
            ownerType = kind.ToString(), ownerId = id, role = "gallery"
        });

    /// <summary>Sends every part of one, and leaves it to be finished.</summary>
    private static async Task<Guid> SendInPartsAsync(ListingPerson person, MediaOwnerType kind, Guid id)
    {
        var upload = (await DataAsync(await StartAsync(person, kind, id))).GetProperty("sessionId").GetGuid();
        using var part = new ByteArrayContent(OnePixelPng);
        await DataAsync(await person.Client.PutAsync($"{Media}/uploads/{upload}/chunks/1", part));

        return upload;
    }

    private static Task<HttpResponseMessage> FinishAsync(ListingPerson person, Guid upload) =>
        person.Client.PostAsync($"{Media}/uploads/{upload}/complete", content: null);

    /// <summary>Uploads a picture in one request, for something or for nothing yet.</summary>
    private static async Task<HttpResponseMessage> SendAsync(
        ListingPerson person,
        byte[] picture,
        MediaOwnerType kind = MediaOwnerType.Unassigned,
        Guid id = default,
        string role = "gallery")
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(picture);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "front.png");
        form.Add(new StringContent("image"), "kind");

        if (kind is not MediaOwnerType.Unassigned)
        {
            form.Add(new StringContent(kind.ToString()), "ownerType");
            form.Add(new StringContent(id.ToString()), "ownerId");
            form.Add(new StringContent(role), "role");
        }

        return await person.Client.PostAsync($"{Media}/uploads/direct", form);
    }

    private static async Task<Guid> MediaIdAsync(HttpResponseMessage uploaded) =>
        (await DataAsync(uploaded)).GetProperty("mediaId").GetGuid();

    private static async Task PutOnPageAsync(ListingPerson owner, Guid business, Guid mediaId, string role = "gallery") =>
        await DataAsync(await owner.PostAsync($"{Providers}/{business}/photos", new { mediaId, role }));

    /// <summary>Each of the places that describe a file, if it does so to them.</summary>
    private static async Task<List<string>> WhereItShowsAsync(
        ListingPerson person, Guid file, byte[] contents, Guid collection)
    {
        var shows = new List<string>();
        var hash = Convert.ToHexStringLower(SHA256.HashData(contents));

        if ((await person.Client.GetAsync($"{Media}/{file}")).IsSuccessStatusCode)
        {
            shows.Add("by itself");
        }

        if (Names(await DataAsync(await person.Client.GetAsync($"{Media}/by-hash/{hash}"))))
        {
            shows.Add("by its contents");
        }

        if (Names((await DataAsync(await person.Client.GetAsync($"{Media}/collections/{collection}"))).GetProperty("items")))
        {
            shows.Add("in the collection");
        }

        return shows;

        bool Names(JsonElement files) =>
            files.EnumerateArray().Any(item => item.GetProperty("mediaId").GetGuid() == file);
    }

    // ── People, and what they have ──────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    private async Task<ListingPerson> ModeratorAsync() => Factory.Person((await SignInAsRoleAsync("Moderator")).Auth);

    /// <summary>Something of theirs that a file can belong to. Nobody else sees it: none of these is published.</summary>
    private static async Task<Guid> ThingAsync(ListingPerson person, MediaOwnerType kind)
    {
        switch (kind)
        {
            case MediaOwnerType.UserProfile:
                return person.Id;

            case MediaOwnerType.Provider:
                return await BusinessAsync(person);

            case MediaOwnerType.HousingListing:
                await person.LandlordAsync("Ama Lets");
                return await person.HomeAsync("Two rooms by the water", publish: false);

            case MediaOwnerType.MarketplaceListing:
                await person.SellerAsync("Ama's Attic");
                return await person.ItemAsync("A bicycle", publish: false);

            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Nothing like that is made here.");
        }
    }

    /// <summary>A business that only its team sees, or one that is open to everybody.</summary>
    private static async Task<Guid> BusinessAsync(ListingPerson owner, bool open = false)
    {
        var id = (await DataAsync(await owner.PostAsync(Providers, new
        {
            name = $"Ama's Kitchen {Guid.NewGuid():N}", providerType = "Business", category = "Restaurants",
            description = "Home cooking, delivered.", countryCode = "GB", cityName = "London", phone = "+447700900456"
        }))).GetProperty("providerId").GetGuid();

        if (open)
        {
            await DataAsync(await owner.Client.PutAsJsonAsync($"{Providers}/{id}/status", new { status = "Active" }, JsonOptions));
        }

        return id;
    }

    /// <summary>No route changes who is on a business's team yet, so the business itself is asked.</summary>
    private Task ChangeTeamAsync(Guid business, Func<Provider, bool> change) =>
        Factory.ChangeAsync(async db => change(
            await db.Set<Provider>().Include(row => row.Members).SingleAsync(row => row.Id == ProviderId.From(business)))
            .Should().BeTrue());

    /// <summary>What a scanner or a moderator decides about a file, through what each of them calls.</summary>
    private Task BecomesAsync(Guid file, string state) =>
        Factory.ChangeAsync(async db =>
        {
            var asset = await db.Set<MediaAsset>().SingleAsync(row => row.Id == MediaId.From(file));
            var now = DateTimeOffset.UtcNow;

            switch (state)
            {
                case NotCleared:
                    asset.RecordScan(VirusScanResult.Failed("integration-scanner", "It did not answer.", now));
                    break;

                case Flagged:
                    asset.RecordScan(VirusScanResult.Infected("integration-scanner", "Eicar-Test-Signature", now));
                    break;

                case Withheld:
                    asset.Withhold("Reported by two members.").IsSuccess.Should().BeTrue();
                    break;
            }
        });

    /// <summary>How many files a member has, and how many uploads that are still open.</summary>
    private Task<(int Files, int Uploads)> SavedForAsync(ListingPerson person)
    {
        var member = UserId.From(person.Id);

        return Factory.ReadAsync(async db => (
            await db.Set<MediaAsset>().CountAsync(row => row.UploadedBy == member),
            await db.Set<UploadSession>().CountAsync(row => row.StartedBy == member)));
    }
}
