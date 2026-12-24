using System.Net;
using System.Net.Http.Json;
using Diaspora.Contracts.Media.V1;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Giving;
using Diaspora.Modules.Financial.Domain.Identifiers;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// The pictures on a fundraiser and on its updates, 23 Dec 2026: there for as long as something shows them, and seen by
/// whoever may see the fundraiser.
/// <para>
/// Nothing claimed them, and Media deletes an upload nothing has claimed after two days, so the page was left with the
/// identifier of a file that was gone. Until then only the member who had uploaded it could open it.
/// </para>
/// <para>
/// The ones that were stored before are in <see cref="StoredFilesTests"/>, and those of somebody who is leaving in
/// <see cref="FinancialHiddenWhileWaitingTests"/>.
/// </para>
/// </summary>
[Collection(FinanceCollection.Name)]
public sealed class FundraiserPicturesTests : PooledIdentityTestBase
{
    public FundraiserPicturesTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── They stay ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_pictures_stay_until_the_fundraiser_shows_others()
    {
        var organizer = await PersonAsync();
        var (cover, newCover) = (await organizer.PictureAsync(), await organizer.PictureAsync());
        var (roof, yard) = (await organizer.PictureAsync(), await organizer.PictureAsync());

        var fundraiser = await organizer.FundraiserAsync(cover, [roof, yard]);
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, cover, roof, yard);
        (await Factory.KeptAsync(cover, roof, yard)).Should().Equal(cover, roof, yard);

        await DataAsync(await organizer.EditFundraiserAsync(fundraiser, new { title = "A roof before Christmas" }));
        await Factory.SweepUploadsAsync();
        (await Factory.KeptAsync(cover, roof, yard)).Should().Equal(
            [cover, roof, yard], "that edit said nothing about them");

        await DataAsync(await organizer.EditFundraiserAsync(
            fundraiser, new { coverImage = $"media:{newCover}", gallery = new[] { $"media:{yard}" } }));
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, newCover);
        (await Factory.KeptAsync(cover, newCover, roof, yard)).Should().Equal(
            [newCover, yard], "no page shows the others");
    }

    /// <summary>Its own thing to hold them, so that the next edit of the fundraiser does not let go of them.</summary>
    [Fact]
    public async Task The_pictures_of_an_update_stay_with_the_update()
    {
        var organizer = await PersonAsync();
        var visitor = await PersonAsync();
        var (cover, beams) = (await organizer.PictureAsync(), await organizer.PictureAsync());
        var fundraiser = await organizer.FundraiserAsync(cover);

        await organizer.FundraiserUpdateAsync(fundraiser, beams);
        await DataAsync(await organizer.EditFundraiserAsync(fundraiser, new { coverImage = "" }));

        // Before the sweep, which would claim it back for the update.
        (await visitor.SeenAsync(beams)).Should().Equal([beams], "that edit took the cover off, and nothing else");

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, cover, beams);
        (await Factory.KeptAsync(cover, beams)).Should().Equal([beams], "no page shows the cover");
    }

    /// <summary>Publishing opens something to give to, with the same cover. The file stays the fundraiser's.</summary>
    [Fact]
    public async Task What_people_give_to_shows_the_cover_that_is_on_the_fundraiser_now()
    {
        var organizer = await PersonAsync();
        var (cover, newCover) = (await organizer.PictureAsync(), await organizer.PictureAsync());
        var fundraiser = await organizer.FundraiserAsync(cover);
        (await CoverOfCauseAsync(fundraiser)).Should().Be(cover.ToString());

        await DataAsync(await organizer.EditFundraiserAsync(fundraiser, new { coverImage = newCover }));
        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, cover, newCover);

        (await CoverOfCauseAsync(fundraiser)).Should().Be(newCover.ToString());
        (await Factory.KeptAsync(cover, newCover)).Should().Equal(newCover);
    }

    /// <summary>
    /// Media keeps what something holds when the member who uploaded it goes, so whoever deletes the fundraiser deletes
    /// its pictures. What an organisation runs goes on without them, and with its pictures.
    /// </summary>
    [Fact]
    public async Task Deleting_an_account_deletes_the_pictures_of_its_own_fundraisers_only()
    {
        var (owner, organizer) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner, organizer);
        var (cover, roof) = (await organizer.PictureAsync(), await organizer.PictureAsync());
        var (beams, unpublished) = (await organizer.PictureAsync(), await organizer.PictureAsync());
        var (bus, garage) = (await organizer.PictureAsync(), await organizer.PictureAsync());

        await organizer.FundraiserUpdateAsync(await organizer.FundraiserAsync(cover, [roof]), beams);
        await organizer.DraftFundraiserAsync(unpublished);
        await organizer.FundraiserUpdateAsync(await organizer.FundraiserAsync(bus, organization: organization), garage);

        await Factory.DeletionDueAtAsync(organizer.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        await Factory.EraseModuleAsync("Financial", organizer.Id);
        await Factory.EraseModuleAsync("Media", organizer.Id);

        (await Factory.KeptAsync(cover, roof, beams, unpublished, bus, garage)).Should().Equal(bus, garage);
        (await owner.SeenAsync(bus, garage)).Should().Equal(bus, garage);
    }

    // ── Who sees them ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Whoever_may_see_the_fundraiser_sees_its_pictures()
    {
        var organizer = await PersonAsync();
        var visitor = await PersonAsync();
        var (cover, roof) = (await organizer.PictureAsync(), await organizer.PictureAsync());

        var fundraiser = await organizer.DraftFundraiserAsync(cover, [roof]);
        (await visitor.SeenAsync(cover, roof)).Should().BeEmpty("nobody else sees a draft");

        await organizer.PublishFundraiserAsync(fundraiser);
        (await visitor.SeenAsync(cover, roof)).Should().Equal(cover, roof);

        // The app asks for a picture by exactly what the page says, and loads what the answer links to without saying
        // who is looking.
        var named = (await visitor.ReadFundraiserAsync(fundraiser)).GetProperty("coverImage").GetString();
        var link = (await visitor.GetAsync($"/api/v1/media/{named}")).GetProperty("url").GetString();
        using var anybody = Factory.CreateClient();
        (await anybody.GetAsync(new Uri(link!).PathAndQuery)).StatusCode.Should().Be(HttpStatusCode.OK);

        await TakeDownAsync(fundraiser);
        (await visitor.SeenAsync(cover, roof)).Should().BeEmpty("staff have taken it down");
        (await organizer.SeenAsync(cover, roof)).Should().Equal([cover, roof], "it is still theirs to look at");
    }

    // ── Whose they are ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_fundraiser_shows_only_its_organizers_own_uploads()
    {
        var theirs = await (await PersonAsync()).PictureAsync();
        var organizer = await PersonAsync();
        var own = await organizer.PictureAsync();

        var started = await organizer.StartFundraiserAsync(own, [theirs]);
        (await Refusal.ReadAsync(started)).Should().Be(Refusal.FileNotFound);
        (await FundraisersOfAsync(organizer)).Should().BeEmpty("none of it was saved");

        var fundraiser = await organizer.FundraiserAsync(cover: null);

        foreach (var picture in new[] { theirs, Guid.NewGuid() })
        {
            var edited = await organizer.EditFundraiserAsync(
                fundraiser,
                new { title = "Another name", coverImage = $"media:{own}", gallery = new[] { $"media:{picture}" } });
            (await Refusal.ReadAsync(edited)).Should().Be(Refusal.FileNotFound);

            var told = await organizer.PostFundraiserUpdateAsync(fundraiser, own, picture);
            (await Refusal.ReadAsync(told)).Should().Be(Refusal.FileNotFound);
        }

        (await FundraisersOfAsync(organizer)).Should().Equal("A roof before the rains, without a picture, told 0 times");
        (await Factory.HolderAsync(theirs)).Should().BeNull();
        (await Factory.HolderAsync(own)).Should().BeNull();
    }

    /// <summary>One upload belongs to one thing, or the next edit of the one would take it off the other.</summary>
    [Fact]
    public async Task A_picture_that_is_on_something_else_has_to_be_uploaded_again()
    {
        var organizer = await PersonAsync();
        var cover = await organizer.PictureAsync();
        await organizer.FundraiserAsync(cover);

        var answer = await Refusal.ReadAsync(await organizer.StartFundraiserAsync(cover));

        answer.Status.Should().Be(HttpStatusCode.BadRequest);
        answer.Code.Should().Be("media.named-file.in-use");
        (await FundraisersOfAsync(organizer)).Should().ContainSingle();
    }

    /// <summary>An edit sends back what is on the page, and several people may run an organisation's fundraiser.</summary>
    [Fact]
    public async Task Somebody_else_who_runs_it_saves_it_with_the_pictures_that_are_there()
    {
        var (owner, organizer) = (await PersonAsync(), await PersonAsync());
        var organization = await OrganizationAsync(owner, organizer);
        var (bus, garage) = (await organizer.PictureAsync(), await owner.PictureAsync());
        var fundraiser = await organizer.FundraiserAsync(bus, organization: organization);

        await DataAsync(await owner.EditFundraiserAsync(
            fundraiser, new { title = "A minibus for the elders", coverImage = bus, gallery = new[] { garage } }));

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, bus, garage);
        (await Factory.KeptAsync(bus, garage)).Should().Equal(bus, garage);
    }

    /// <summary>The pictures from before are gone, and a fundraiser goes on naming them until somebody changes them.</summary>
    [Fact]
    public async Task A_fundraiser_whose_picture_was_lost_can_still_be_changed()
    {
        var organizer = await PersonAsync();
        var (lost, found) = (Guid.NewGuid(), await organizer.PictureAsync());
        var fundraiser = await organizer.FundraiserAsync(cover: null);
        await Factory.ChangeAsync(async db =>
        {
            var id = CampaignId.From(fundraiser);
            var stored = await db.Set<Campaign>().SingleAsync(row => row.Id == id);

            db.Entry(stored).Property(row => row.CoverImageReference).CurrentValue = lost.ToString();
        });

        await DataAsync(await organizer.EditFundraiserAsync(
            fundraiser, new { title = "Another name", coverImage = lost }));
        await DataAsync(await organizer.EditFundraiserAsync(fundraiser, new { coverImage = found }));

        (await Factory.HolderAsync(found)).Should().Be((MediaOwnerType.Fundraiser, fundraiser));
    }

    /// <summary>
    /// The sweep looks for an identifier in the text of a row, and the text is kept as it was sent. Each of these is the
    /// only picture of its row, so nothing else leads the sweep to it.
    /// </summary>
    [Fact]
    public async Task A_picture_that_was_named_in_capitals_is_found_by_the_sweep_too()
    {
        var organizer = await PersonAsync();
        var (first, second) = (
            await organizer.FundraiserAsync(cover: null), await organizer.FundraiserAsync(cover: null));
        Guid[] pictures =
            [await organizer.PictureAsync(), await organizer.PictureAsync(), await organizer.PictureAsync()];
        var named = pictures.Select(picture => picture.ToString().ToUpperInvariant()).ToArray();

        await DataAsync(await organizer.EditFundraiserAsync(first, new { coverImage = named[0] }));
        await DataAsync(await organizer.EditFundraiserAsync(second, new { gallery = new[] { named[1] } }));
        await DataAsync(await organizer.PostFundraiserUpdateAsync(second, [named[2]]));
        await Factory.ForgetClaimsAsync(pictures);

        await Factory.SweepAfterAsync(UploadTestDriver.PastTheGrace, pictures);

        (await Factory.KeptAsync(pictures)).Should().Equal(pictures);
    }

    // ── People, and what they did ────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    /// <summary>An organisation, and somebody else who raises money for it.</summary>
    private static async Task<Guid> OrganizationAsync(ListingPerson owner, ListingPerson administrator)
    {
        const string Organizations = "/api/v1/community-life/organizations";

        var id = (await DataAsync(await owner.PostAsync(Organizations, new
        {
            name = $"Association {Guid.NewGuid():N}",
            summary = "People who look after each other.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other.",
            membershipPolicy = "Open"
        }))).GetProperty("organizationId").GetGuid();
        await DataAsync(await owner.PostAsync($"{Organizations}/{id}/publish", new { }));

        var membership = (await DataAsync(await administrator.PostAsync($"{Organizations}/{id}/members", new { })))
            .GetProperty("membershipId").GetGuid();
        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Organizations}/{id}/members/{membership}/role", new { role = "Administrator" }, JsonOptions));

        return id;
    }

    /// <summary>A moderator hides it, by deciding a case about it.</summary>
    private async Task TakeDownAsync(Guid fundraiser)
    {
        const string Trust = "/api/v1/trust/moderation";
        const string Note = "Reported as a copy of another member's appeal.";

        var (_, auth) = await SignInAsRoleAsync("Moderator");
        var moderator = Factory.Person(auth);

        var item = (await DataAsync(await moderator.PostAsync(
                $"{Trust}/cases",
                new { contentType = "fundraiser", contentId = fundraiser, reasonCode = "Duplicate", note = Note })))
            .GetProperty("itemId").GetGuid();

        await DataAsync(await moderator.PostAsync($"{Trust}/queue/{item}/assign", new { }));
        await DataAsync(await moderator.PostAsync(
            $"{Trust}/queue/{item}/decision",
            new { outcome = "HidePendingReview", reasonCode = "Duplicate", note = Note }));
    }

    /// <summary>What the cause that a fundraiser opened shows, which is what people give to.</summary>
    private Task<string?> CoverOfCauseAsync(Guid fundraiser) =>
        Factory.ReadAsync(async db =>
        {
            var id = CampaignId.From(fundraiser);
            var opened = await db.Set<Campaign>().AsNoTracking().SingleAsync(row => row.Id == id);
            var cause = await db.Set<DonationCause>().AsNoTracking().SingleAsync(row => row.Id == opened.CauseId);

            return cause.MediaReference;
        });

    /// <summary>What a member's fundraisers say now, one line for each.</summary>
    private Task<List<string>> FundraisersOfAsync(ListingPerson organizer) =>
        Factory.ReadAsync(async db =>
        {
            var fundraisers = await db.Set<Campaign>().AsNoTracking()
                .Where(row => row.OrganizerUserId == organizer.Id)
                .OrderBy(row => row.CreatedAt)
                .ToListAsync();
            var told = await db.Set<CampaignUpdate>().CountAsync(row => row.AuthorUserId == organizer.Id);

            return fundraisers
                .Select(row => $"{row.Title}, "
                    + (row.CoverImageReference is null && row.Gallery.Length == 0 ? "without a picture" : "with pictures")
                    + $", told {told} times")
                .ToList();
        });
}
