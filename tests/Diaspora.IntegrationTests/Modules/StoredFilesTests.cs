using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.Housing.Domain.Landlords;
using Diaspora.Modules.Marketplace.Domain.Sellers;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The files a member puts on something of their own, two days after they saved it, 23 Dec 2026: a seller's logo and
/// banner, a landlord's logo and the pictures of a poll. And every kind of file that a row names, when nothing holds it.
/// <para>
/// Each was stored by its identifier and claimed by nobody. Media deletes an upload nothing has claimed after two days,
/// so the page was left with the identifier of a file that was gone.
/// </para>
/// <para>
/// What is sent to be checked is in <see cref="ReviewEvidenceTests"/>, the files of a grant application are in
/// <see cref="CreatorPlatformTests"/>, and the same sweeps on PostgreSQL in <see cref="StoredFilesPostgresTests"/>.
/// </para>
/// </summary>
[Collection(AssortedCollection.Name)]
public sealed class StoredFilesTests : PooledIdentityTestBase
{
    public StoredFilesTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── A seller's page ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_sellers_logo_and_banner_stay_until_the_page_shows_others()
    {
        var seller = await PersonAsync();
        await seller.SellerAsync("Ama's Attic");
        var logo = await seller.PictureAsync();
        var banner = await seller.PictureAsync();
        var newLogo = await seller.PictureAsync();

        await DataAsync(await seller.EditSellerAsync("Ama's Attic", logo, banner));
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, logo, banner);
        (await Factory.KeptAsync(logo, banner)).Should().Equal(logo, banner);

        await DataAsync(await seller.EditSellerAsync("Ama's Attic", newLogo, banner));
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, newLogo);
        (await Factory.KeptAsync(logo, newLogo, banner)).Should().Equal([newLogo, banner], "no page shows the first logo");
    }

    [Fact]
    public async Task A_sellers_page_shows_only_the_sellers_own_uploads()
    {
        var theirs = await (await PersonAsync()).PictureAsync();
        var seller = await PersonAsync();
        await seller.SellerAsync("Ama's Attic");
        var own = await seller.PictureAsync();

        foreach (var banner in new[] { theirs, Guid.NewGuid() })
        {
            var answer = await seller.EditSellerAsync("Another name", own, banner);

            (await Refusal.ReadAsync(answer)).Should().Be(Refusal.FileNotFound);
        }

        (await Factory.ReadAsync(db => db.Set<SellerProfile>().AsNoTracking()
                .Where(page => page.OwnerUserId == UserId.From(seller.Id))
                .Select(page => new { page.Identity.DisplayName, page.LogoMediaId, page.BannerMediaId })
                .SingleAsync()))
            .Should().BeEquivalentTo(
                new { DisplayName = "Ama's Attic", LogoMediaId = (Guid?)null, BannerMediaId = (Guid?)null },
                "none of the edit was saved");
        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await Factory.HolderAsync(own)).Should().BeNull();
    }

    /// <summary>One upload belongs to one thing, or deleting the listing would take the logo off the page.</summary>
    [Fact]
    public async Task A_photo_that_is_on_a_listing_has_to_be_uploaded_again_to_be_a_logo()
    {
        var seller = await PersonAsync();
        await seller.SellerAsync("Ama's Attic");
        var photo = await seller.PictureAsync();
        var bicycle = await seller.ItemAsync("Blue bicycle", publish: false, alsoShows: photo);

        var answer = await Refusal.ReadAsync(await seller.EditSellerAsync("Ama's Attic", logo: photo, banner: null));

        answer.Status.Should().Be(HttpStatusCode.BadRequest);
        answer.Code.Should().Be("media.named-file.in-use");
        (await Factory.HolderAsync(photo)).Should().Be((MediaOwnerType.MarketplaceListing, bicycle));
    }

    // ── A landlord's page ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_landlords_logo_stays_until_it_is_replaced_or_taken_off()
    {
        var landlord = await PersonAsync();
        var first = await landlord.PictureAsync();
        var second = await landlord.PictureAsync();

        await landlord.LandlordAsync("Ama Lets", logo: first);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, first);
        (await Factory.KeptAsync(first)).Should().Equal(first);

        await DataAsync(await EditLandlordAsync(landlord, new { logoMediaId = second }));
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, second);
        (await Factory.KeptAsync(first, second)).Should().Equal(second);

        await DataAsync(await EditLandlordAsync(landlord, new { bio = "Three homes in Quatre Bornes." }));
        await Factory.SweepUploadsAsync();
        (await Factory.KeptAsync(second)).Should().Equal([second], "that edit said nothing about the logo");

        await DataAsync(await EditLandlordAsync(landlord, new { logoMediaId = Guid.Empty }));
        await Factory.SweepUploadsAsync();
        (await Factory.KeptAsync(second)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_landlords_page_shows_only_the_landlords_own_upload()
    {
        var theirs = await (await PersonAsync()).PictureAsync();
        var landlord = await PersonAsync();

        var opened = await landlord.PostAsync(
            $"{Housing}/landlords",
            new { displayName = "Ama Lets", kind = "Individual", countryCode = "MU", logoMediaId = theirs });
        (await Refusal.ReadAsync(opened)).Should().Be(Refusal.FileNotFound);
        (await NamesAsync(landlord)).Should().BeEmpty("no page was opened");

        await landlord.LandlordAsync("Ama Lets");
        var edited = await EditLandlordAsync(landlord, new { displayName = "Another name", logoMediaId = theirs });
        (await Refusal.ReadAsync(edited)).Should().Be(Refusal.FileNotFound);
        (await NamesAsync(landlord)).Should().Equal("Ama Lets");

        (await Factory.HolderAsync(theirs)).Should().BeNull();
    }

    // ── A poll ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_pictures_of_a_poll_stay_with_it()
    {
        var author = await PersonAsync();
        var market = await author.PictureAsync();
        var beach = await author.PictureAsync();

        // Two options may show the same picture.
        var post = await author.PollAsync(market, beach, beach);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, market, beach);

        (await Factory.KeptAsync(market, beach)).Should().Equal(market, beach);
        (await Factory.HolderAsync(market)).Should().Be((MediaOwnerType.CommunityUpdate, post));
    }

    [Fact]
    public async Task A_poll_shows_only_its_authors_own_uploads()
    {
        var theirs = await (await PersonAsync()).PictureAsync();
        var author = await PersonAsync();
        var own = await author.PictureAsync();

        (await Refusal.ReadAsync(await author.PostPollAsync(own, theirs))).Should().Be(Refusal.FileNotFound);

        (await Factory.ReadAsync(db => db.Set<CommunityPost>().CountAsync(post => post.AuthorId == UserId.From(author.Id))))
            .Should().Be(0);
        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await Factory.HolderAsync(own)).Should().BeNull();
    }

    // ── What was stored before its row held it ───────────────────────────────────────────────

    /// <summary>
    /// The sweep asks every module what its rows name before it deletes what nothing holds. That is how the files that
    /// were already stored are kept, and what keeps one if a claim is ever forgotten again.
    /// </summary>
    [Fact]
    public async Task What_a_row_names_and_nothing_holds_is_held_for_it_by_the_next_sweep()
    {
        var stored = await Factory.StoreOneOfEachAsync(await PersonAsync());
        Guid[] files = [.. stored.Keys];
        await Factory.ForgetClaimsAsync(files);

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, files);

        (await Factory.KeptAsync(files)).Should().Equal(files);

        foreach (var (file, holder) in stored)
        {
            (await Factory.HolderAsync(file)).Should().Be(holder);
        }
    }

    [Fact]
    public async Task The_sweep_holds_nothing_for_a_row_whose_owner_did_not_upload_it()
    {
        var stored = await Factory.StoreOneOfEachAsync(await PersonAsync());
        Guid[] files = [.. stored.Keys];
        await Factory.ForgetClaimsAsync(files);
        await Factory.GiveUploadsToAsync((await PersonAsync()).Id, files);

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, files);

        (await Factory.KeptAsync(files)).Should().BeEmpty();
    }

    // ── People, and what they save ───────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    private static Task<HttpResponseMessage> EditLandlordAsync(ListingPerson landlord, object edit) =>
        landlord.Client.PatchAsJsonAsync($"{Housing}/landlords/me", edit, JsonOptions);

    private Task<List<string>> NamesAsync(ListingPerson landlord) =>
        Factory.ReadAsync(db => db.Set<LandlordProfile>().AsNoTracking()
            .Where(page => page.OwnerUserId == UserId.From(landlord.Id))
            .Select(page => page.Identity.DisplayName)
            .ToListAsync());
}
