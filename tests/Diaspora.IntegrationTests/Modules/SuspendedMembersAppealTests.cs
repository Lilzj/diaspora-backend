using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Media.Contracts.V1.Responses;
using Diaspora.Modules.Trust.Contracts.V1.Responses;
using FluentAssertions;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The photos a suspended member sends with an appeal, 24 Dec 2026.
/// <para>
/// They could appeal in words and upload nothing, so whoever reviewed the appeal had only what they wrote. There is one
/// upload they may use now, for an appeal and for nothing else.
/// </para>
/// <para>
/// A suspended member still edits the shop and the listings they had, and those take pictures. So most of what is asked
/// here is where such a photo does not go.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class SuspendedMembersAppealTests : TrustOutcomeTestBase
{
    private const string Appeals = "/api/v1/trust/appeals";
    private const string Marketplace = "/api/v1/marketplace";
    private const string Media = "/api/v1/media";

    public SuspendedMembersAppealTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task Whoever_reviews_the_appeal_can_open_the_photo_that_came_with_it()
    {
        var member = await SuspendedAsync();
        var photo = await member.Client.UploadForAppealAsync();

        var appeal = await AppealWithAsync(member, photo);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, photo);

        var reviewer = await StaffAsync();
        var opened = await IdentityApiClient.ReadDataAsync<AppealDetailResponse>(
            await reviewer.Client.GetAsync($"{Appeals}/{appeal}"));

        opened.EvidenceUrls.Should().ContainSingle();
        (await reviewer.Client.GetByteArrayAsync(opened.EvidenceUrls[0])).Should().NotBeEmpty();
    }

    [Fact]
    public async Task A_photo_that_no_appeal_was_sent_with_is_gone_after_two_days()
    {
        var member = await SuspendedAsync();
        var photo = await member.Client.UploadForAppealAsync();

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, photo);

        (await Factory.IsKeptAsync(photo)).Should().BeFalse();
        (await Refusal.ReadAsync(await FileAppealAsync(member, photo))).Should().Be(Refusal.ReviewFileNotFound);
    }

    // ── What stays closed ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_other_way_to_upload_stays_closed_to_them()
    {
        var member = await SuspendedAsync();

        foreach (var kind in new[] { "image", "verificationDocument" })
        {
            (await member.Client.SendPhotoAsync($"{Media}/uploads/direct", ("kind", kind)))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);

            (await member.Client.PostAsJsonAsync(
                    $"{Media}/uploads",
                    new { kind, fileName = "pixel.png", contentType = "image/png", sizeBytes = 70 },
                    JsonOptions))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    /// <summary>What the photo is, who may see it and whose page it is on are not the form's to say.</summary>
    [Fact]
    public async Task The_photo_is_private_and_on_no_page_whatever_else_the_form_says()
    {
        var member = await SuspendedAsync();

        var uploaded = await IdentityApiClient.ReadDataAsync<MediaAssetResponse>(await member.Client.SendPhotoAsync(
            UploadTestDriver.ForAppeal,
            ("kind", "image"),
            ("visibility", "public"),
            ("ownerType", nameof(MediaOwnerType.UserProfile)),
            ("ownerId", member.Id.ToString()),
            ("role", MediaReferenceRoles.Avatar)));

        (uploaded.Kind, uploaded.Visibility, uploaded.RequiresSignedAccess)
            .Should().Be(("verificationDocument", "private", true));
        (await Factory.HolderAsync(uploaded.MediaId)).Should().BeNull();
        await ShouldBeSeenByNobodyElseAsync(uploaded.MediaId);
    }

    [Fact]
    public async Task It_goes_on_nothing_they_still_run_and_in_no_check()
    {
        var (phone, auth) = await RegisterVerifiedMemberAsync();
        var seller = Factory.Person(auth);
        await seller.SellerAsync("Ama's bicycles");
        var item = await seller.ItemAsync("A blue bicycle");

        var member = await SuspendedAsync(phone, auth.User.Id);
        var photo = await member.Client.UploadForAppealAsync();

        await SucceededAsync(await EditShopAsync(member, logo: null));
        (await Refusal.ReadAsync(await EditShopAsync(member, photo))).Code.Should().Be("media.named-file.in-use");

        await member.Client.PostAsJsonAsync($"{Marketplace}/listings/{item}/media", new { mediaId = photo }, JsonOptions);
        await Factory.DrainOutboxAsync();
        await ShouldBeSeenByNobodyElseAsync(photo);

        (await Refusal.ReadAsync(await AskForACheckAsync(member, photo))).Should().Be(Refusal.ReviewFileNotFound);
        (await Factory.HolderAsync(photo)).Should().BeNull("nothing of this has taken it");

        var appeal = await AppealWithAsync(member, photo);

        // Two reviews may share a file, and this one they do not share.
        (await Refusal.ReadAsync(await AskForACheckAsync(member, photo))).Should().Be(Refusal.ReviewFileNotFound);
        (await Factory.HolderAsync(photo)).Should().Be((MediaOwnerType.Verification, appeal));
    }

    // ── How much ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Twenty_may_wait_for_an_appeal_and_sending_one_makes_room()
    {
        var member = await SuspendedAsync();
        var waiting = new List<Guid>();

        while (waiting.Count < 20)
        {
            waiting.Add(await member.Client.UploadForAppealAsync());
        }

        (await Refusal.ReadAsync(await member.Client.SendPhotoAsync(UploadTestDriver.ForAppeal))).Should().Be(new Refusal(
            HttpStatusCode.TooManyRequests,
            "media.upload.appeal-full",
            "You have added too many photos without sending an appeal. "
            + "Send it with the ones you have, or try again in two days."));

        await AppealWithAsync(member, [.. waiting.Take(10)]);

        await member.Client.UploadForAppealAsync();
    }

    [Fact]
    public async Task One_photo_has_at_most_the_five_megabytes_of_an_identity_document()
    {
        var member = await SuspendedAsync();
        var tooLarge = new byte[(5 * 1024 * 1024) + 1];

        (await Refusal.ReadAsync(await member.Client.SendFileAsync(UploadTestDriver.ForAppeal, tooLarge)))
            .Code.Should().Be("media.upload.too-large");
    }

    // ── People, and what they send ───────────────────────────────────────────────────────────

    private async Task<Person> SuspendedAsync()
    {
        var (phone, auth) = await RegisterAndVerifyAsync();

        return await SuspendedAsync(phone, auth.User.Id);
    }

    private async Task<Person> SuspendedAsync(string phone, Guid member)
    {
        await SuspendAsync(member, await StaffAsync(), await StaffAsync());

        return await SignInAsync(phone);
    }

    private static Task<HttpResponseMessage> FileAppealAsync(Person member, params Guid[] photos) =>
        member.Client.PostAsJsonAsync(
            Appeals,
            new
            {
                type = "Suspension",
                targetId = member.Id.ToString(),
                reason = "Somebody else had my password. The photo is the police report.",
                additionalDocuments = photos.Select(MediaFileReference.To)
            },
            JsonOptions);

    private static async Task<Guid> AppealWithAsync(Person member, params Guid[] photos) =>
        (await IdentityApiClient.ReadDataAsync<Filed>(await FileAppealAsync(member, photos))).AppealId;

    private static Task<HttpResponseMessage> AskForACheckAsync(Person member, Guid photo) =>
        member.Client.PostAsJsonAsync(
            $"{Verifications}/country",
            new
            {
                countryCode = "MU",
                documentType = "UtilityBill",
                documentReference = MediaFileReference.To(photo),
                arrivalDate = new DateOnly(2020, 3, 1)
            },
            JsonOptions);

    private static Task<HttpResponseMessage> EditShopAsync(Person member, Guid? logo) =>
        member.Client.PutAsJsonAsync(
            $"{Marketplace}/sellers/me",
            new { displayName = "Ama's bicycles", kind = "Individual", countryCode = "MU", logoMediaId = logo },
            JsonOptions);

    private async Task ShouldBeSeenByNobodyElseAsync(Guid photo)
    {
        foreach (var reader in new[] { SignedOut(), await MemberAsync() })
        {
            (await reader.Client.GetAsync($"{Media}/{photo}/variants/medium")).IsSuccessStatusCode.Should().BeFalse();
            (await reader.Client.GetAsync($"{Media}/{photo}/content")).IsSuccessStatusCode.Should().BeFalse();
        }
    }

    private sealed record Filed(Guid AppealId);
}
