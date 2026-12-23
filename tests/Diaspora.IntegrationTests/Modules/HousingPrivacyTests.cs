using System.Globalization;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.Contracts.Housing.V1.Events;
using Diaspora.Contracts.Moderation.V1;
using Diaspora.Contracts.Moderation.V1.Events;
using Diaspora.Contracts.Trust.V1.Events;
using Diaspora.Domain.Abstractions;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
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
using Diaspora.Modules.Notifications.Catalog.Rules;
using Diaspora.Persistence;
using Diaspora.Platform.Messaging.Outbox.Model;
using Diaspora.Platform.Operations.Privacy;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// Housing's erasure and export: PR 5b of the erasure sequence, 22 Dec 2026.
/// <para>
/// A member can have looked for a home, let one, or both, and the two leave differently. Somebody who was looking takes
/// everything with them but the tenancies, which are the landlords' records too. A landlord leaves behind, closed and
/// emptied, whatever another member viewed, asked for, lived in or reviewed: that member's own list has nothing else to
/// say where they had been. What must not be left is where it is, for it may be the landlord's own door. Every
/// assertion reads the tables through a fresh scope with the query filters off, so a row that is only marked deleted is
/// still seen, and every member is only the rows named for them, because the database is shared by everything in the
/// collection.
/// </para>
/// </summary>
[Collection(HousingCollection.Name)]
public sealed class HousingPrivacyTests : PooledIdentityTestBase
{
    private const string Module = "Housing";
    private const string Homes = ListingsTestDriver.Housing;
    private const string Closed = "The landlord closed their account.";
    private const string Reminder = NotificationTemplateKeys.HousingViewingReminder;

    /// <summary>Data sets the erasure keeps unchanged, which report the same on every run.</summary>
    private static readonly string[] KeptDataSets =
    [
        "homes you signed for or lived in", "homes other people viewed, asked for or reviewed",
        "homes another member lives in or signed for", "your landlord profile", "homes and a landlord profile under review",
        "moderation notes you wrote about homes"
    ];

    /// <summary>What only the landlord of these tests ever writes. None of it may be left on a page that was emptied.</summary>
    private static readonly string[] LandlordsOwnWords =
    [
        "Mensah", "5250 1234", "23052501234", "ama@example.com", "blue gate", "next door", "small garden", "Quatre Bornes",
        "quatre-bornes", "Plaines Wilhems", "Flat 3", "\"72249\"", "57.4791", "No shoes", "front room"
    ];

    public HousingPrivacyTests(CustomWebApplicationFactory factory) : base(factory) { }

    // ── Looking for a home ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Somebody_looking_for_a_home_leaves_only_where_they_lived_and_the_landlords_are_told()
    {
        var member = await PersonAsync();
        var kofi = await PersonAsync();
        var rival = await PersonAsync();
        var landlord = await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        (await kofi.Client.PatchAsJsonAsync($"{Homes}/landlords/me", new { bio = "Open on Saturdays." }))
            .StatusCode.Should().Be(HttpStatusCode.OK, "the landlord's own hand is the last on their row");

        var flat = await kofi.HomeAsync("Sunny flat");
        var studio = await kofi.HomeAsync("Quiet studio");
        var hostel = await kofi.HomeAsync("Hostel by the park", units: 3);
        var house = await kofi.HomeAsync("House with a garden");
        var cottage = await kofi.HomeAsync("Cottage");

        // Somebody else with the same landlord, whose viewing and review are theirs to keep.
        var rivals = await rival.AskToViewAsync(flat);
        await rival.ReviewLandlordAsync(landlord, await rival.RentAsync(kofi, cottage), 5, "Repairs the same day.");

        // A viewing nobody has answered, one agreed, a bed asked for, and a home they moved into.
        await member.AskToViewAsync(flat);
        await kofi.AgreeAsync(await member.AskToViewAsync(studio), DateTimeOffset.UtcNow.AddDays(4));
        await member.AskForHomeAsync(hostel);
        var tenancy = await member.RentAsync(kofi, house);
        await member.ReviewLandlordAsync(landlord, tenancy, 2, "The wall was wet.");

        // What they said about a neighbourhood, and what they agreed with that somebody else said.
        var area = await NeighbourhoodAsync(member, rival);
        await rival.AgreeWithAsync(area.Members);
        await kofi.AgreeWithAsync(area.Rivals);
        await member.AgreeWithAsync(area.Rivals);
        await Factory.DrainOutboxAsync();

        (await ReadHomeAsync(hostel)).Availability.ReservedUnits.Should().Be(1);
        var rated = await ReadLandlordAsync(landlord);
        rated.ReviewSummary.Average.Should().Be(3.5);
        var stamp = rated.ModifiedBy;
        stamp.Should().NotBeNull("or the check on it below proves nothing");
        stamp.Should().NotContain(member.Id.ToString(), "a review changes the figures on the landlord's row, and not who last wrote it");
        var agreedWith = await ReadInsightAsync(area.Rivals);
        agreedWith.EndorsementCount.Should().Be(2);
        agreedWith.ModifiedBy.Should().Contain(member.Id.ToString(), "or the check on it below proves nothing");

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var told = await Factory.NoticesAsync(kofi.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("viewings you asked for").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("requests you made for a home").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("homes you signed for or lived in").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("what you wrote about the homes you signed for or lived in").Should().Be((ErasureOutcome.Anonymized, 1));
        preview.Outcome("reviews you wrote about landlords").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("what you wrote about neighbourhoods").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("what other people wrote about neighbourhoods that you agreed with").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("your landlord profile").Should().Be((ErasureOutcome.NothingHeld, 0));
        ShouldAlwaysSayWhy(preview);

        (await Factory.PreviewAccountErasureAsync(member.Id)).ModulesWithoutErasureProvider.Should().NotContain(Module);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // The one tenancy is left, with what was agreed and nothing the member wrote.
        var left = (await RequestsOfAsync(member.Id)).Should().ContainSingle().Subject;
        left.Id.Value.Should().Be(tenancy);
        left.Status.Should().Be(HousingReservationStatus.Occupied);
        left.Message.Should().BeNull();
        left.Terms.AgreedRent.Should().Be(14_000m);
        (await CountAsync<HousingViewing>(row => row.SeekerUserId == UserId.From(member.Id))).Should().Be(0);
        (await CountAsync<LandlordReview>(row => row.ReviewerId == UserId.From(member.Id))).Should().Be(0);
        (await CountAsync<NeighborhoodInsight>(row => row.AuthorId == UserId.From(member.Id))).Should().Be(0);
        (await CountAsync<NeighborhoodInsightEndorsement>(row => row.MemberId == UserId.From(member.Id))).Should().Be(0);
        (await CountAsync<NeighborhoodInsightEndorsement>(row => row.InsightId == NeighborhoodInsightId.From(area.Members)))
            .Should().Be(0, "nobody can agree with what is not there");

        // The bed is to let again, and nobody else lost anything.
        (await ReadHomeAsync(hostel)).Should().Match<HousingListing>(row =>
            row.Availability.ReservedUnits == 0 && row.Availability.AvailableUnits == 3 && row.Status == HousingListingStatus.Available);
        (await ReadHomeAsync(house)).Availability.OccupiedUnits.Should().Be(1, "who lives there is not a matter of who has an account");
        (await ReadViewingAsync(rivals)).Should().Match<HousingViewing>(row => row.IsOpen && row.Message != null);

        // Both counts are what everybody else gave, and neither row says whose leaving changed it.
        rated = await ReadLandlordAsync(landlord);
        rated.ReviewSummary.TotalReviews.Should().Be(1);
        rated.ReviewSummary.Average.Should().Be(5);
        rated.ModifiedBy.Should().Be(stamp);
        agreedWith = await ReadInsightAsync(area.Rivals);
        agreedWith.EndorsementCount.Should().Be(1);
        (agreedWith.ModifiedBy ?? string.Empty).Should().NotContain(member.Id.ToString());
        (await Factory.ReadAsync(db => db.Set<NeighborhoodProfile>().AsNoTracking().SingleAsync(row => row.AreaId == area.Id)))
            .ApprovedInsightCount.Should().Be(1);

        // The landlord hears of what was still open, by the home and never by the seeker.
        await Factory.DrainOutboxAsync();

        var news = New(await Factory.NoticesAsync(kofi.Id), told);
        news.Select(notice => (notice.Title, notice.Route)).Should().BeEquivalentTo(
        [
            ("Viewing request withdrawn", $"/housing/{flat}"),
            ("Viewing cancelled", $"/housing/{studio}"),
            ("Request withdrawn", $"/housing/{hostel}")
        ]);
        news.Select(notice => notice.Body).Should().NotContain(body => body.Contains(member.Name, StringComparison.Ordinal))
            .And.Contain("A member has withdrawn their request for \"Hostel by the park\", so you no longer need to hold it for them.");

        // Their own record of the tenancy says as much as it did.
        var lets = Rows(await kofi.GetAsync($"{Homes}/reservations?side=landlord&activeOnly=false"));
        var let = lets.Single(row => row.GetProperty("id").GetGuid() == tenancy);
        let.GetProperty("listingTitle").GetString().Should().Be("House with a garden");
        let.GetProperty("terms").GetRawText().Should().Contain("14000");
        let.GetRawText().Should().NotContain("5712 9876");

        // Nothing those events reached wrote about the member, and a second run finds only the tenancy.
        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        await AgainAsync(member);
        (await ReadHomeAsync(hostel)).Availability.AvailableUnits.Should().Be(3, "nothing is put back twice");
    }

    // ── Letting one ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_landlord_leaves_and_whoever_dealt_with_them_is_told_and_can_still_open_it()
    {
        var member = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        var (cal, dee) = (await PersonAsync(), await PersonAsync());
        var (eve, gus) = (await PersonAsync(), await PersonAsync());
        var stranger = await PersonAsync();
        var landlord = await member.LandlordAsync("Ama Mensah");

        // A door and a pin that no other row in the database has, so that they can be looked for everywhere.
        var street = $"Rue {Guid.NewGuid():N}";
        var pin = $"-20.2{Random.Shared.Next(1_000, 9_999)}7";
        var latitude = double.Parse(pin, CultureInfo.InvariantCulture);

        Task<Guid> Home(string title, bool publish = true, int units = 1) =>
            member.HomeAsync(title, publish, units, street: street, latitude: latitude);

        var flat = await Home("Sunny flat");
        var studio = await Home("Quiet studio");
        var hostel = await Home("Hostel by the park", units: 3);
        var house = await Home("House with a garden");
        var loft = await Home("Loft");
        var annexe = await Home("Annexe");
        await Home("Attic", publish: false);

        // Ana waits for an answer, Ben for the day, and Cal for a bed. Dee lives there and wrote about it. Gus has
        // signed and has still to move. Eve was turned down long since, for a viewing and for a bed.
        var anas = await ana.AskToViewAsync(flat);
        var bens = await ben.AskToViewAsync(studio);
        await member.AgreeAsync(bens, DateTimeOffset.UtcNow.AddDays(4));
        var cals = await cal.AskForHomeAsync(hostel);
        var dees = await dee.RentAsync(member, house);
        await dee.ReviewLandlordAsync(landlord, dees, 4, "Quiet, and warm in July.");
        var guss = await gus.RentAsync(member, loft, movedIn: false);
        await member.CancelViewingAsync(await eve.AskToViewAsync(flat), "My sister is moving in.");
        var eves = await eve.AskForHomeAsync(hostel);
        await member.MoveRequestAsync(eves, "Decline", "My cousin wants it.");
        await WithReviewAsync(landlord, review => review.Respond("Thank you! Ring Ama any time.", DateTimeOffset.UtcNow));

        var boosts = new[]
        {
            await Factory.BoostAsync(MonetizationSubjectType.HousingListing, annexe, member.Id),
            await Factory.BoostAsync(MonetizationSubjectType.HousingListing, flat, member.Id)
        };

        // Three checks: two refused, with the reviewer's sentence, and one still waiting for an answer.
        var checks = new { Landlord = Guid.NewGuid(), Flat = Guid.NewGuid(), Studio = Guid.NewGuid() };
        await WithLandlordAsync(landlord, row => Refuse(row, member, checks.Landlord));
        await WithHomeAsync(flat, row => Refuse(row, member, checks.Flat));
        await WithHomeAsync(studio, row => row.SubmitForVerification(checks.Studio, UserId.From(member.Id), DateTimeOffset.UtcNow)
            .IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();

        var all = await HomesOfAsync(landlord);
        all.Should().HaveCount(7);
        var files = await Factory.FilesAsync([.. all.SelectMany(home => home.MediaReferences).Select(photo => photo.MediaId)]);
        files.Should().HaveCount(7);
        (await Factory.TablesHoldingAsync(street)).Should().NotBeEmpty("or looking for it below proves nothing");
        (await Factory.TablesHoldingAsync(pin)).Should().NotBeEmpty("or looking for it below proves nothing");

        await Factory.DeletionDueAtAsync(member.Id, DateTimeOffset.UtcNow.AddMinutes(-1));
        var footprint = await Factory.FootprintAsync(member.Id);
        var before = new Dictionary<Guid, List<MemberNotice>>();

        foreach (var person in new[] { ana, ben, cal, dee, eve, gus })
        {
            before[person.Id] = await Factory.NoticesAsync(person.Id);
        }

        before[ben.Id].Should().ContainSingle(notice => notice.TemplateKey == Reminder).Which.IsWaiting.Should().BeTrue();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);

        preview.Outcome("homes nobody else asked about").Should().Be((ErasureOutcome.Deleted, 2), "the annexe and the draft");
        preview.Outcome("homes other people viewed, asked for or reviewed").Should().Be((ErasureOutcome.Retained, 3));
        preview.Outcome("homes another member lives in or signed for").Should().Be((ErasureOutcome.Retained, 2));
        preview.Result("homes another member lives in or signed for").Reason.Should().StartWith("Another member's tenancy depends on them.");
        preview.Outcome("figures of your homes").Should().Be((ErasureOutcome.Deleted, 7));
        preview.Outcome("your landlord profile").Should().Be((ErasureOutcome.Retained, 1));
        preview.Outcome("your details on that profile and those homes, and what you wrote to people who asked about them").Should().Be(
            (ErasureOutcome.Anonymized, 9), "the profile, five homes, where Ben was to come, and what Eve was told twice");
        preview.Outcome("your replies to reviews").Should().Be((ErasureOutcome.Deleted, 1));
        preview.Outcome("viewings you asked for").Should().Be((ErasureOutcome.NothingHeld, 0));
        ShouldAlwaysSayWhy(preview);

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        // Its last step. Until the account is closed, everything of theirs is out of sight whatever became of it.
        await Factory.EraseAccountAsync(member.Id);
        await Factory.DrainOutboxAsync();

        // What nobody dealt with is gone, with everything that hung off it.
        var kept = await HomesOfAsync(landlord);
        kept.Select(home => home.Id.Value).Should().BeEquivalentTo([flat, studio, hostel, house, loft]);
        (await CountAsync<HousingAnalytics>(row => row.LandlordId == LandlordProfileId.From(landlord))).Should().Be(0);
        (await Factory.StoredAsync(files)).Should().Be(0, "the photos went from everything, kept or not");
        kept.SelectMany(home => home.MediaReferences).Should().BeEmpty("nothing that stays may point at a file that is gone");

        // The exact address first of all: from the homes that stay, and from every table there is.
        kept.Should().OnlyContain(home => home.Address == PropertyAddress.Undisclosed && home.Location.CityName == null);
        (await Factory.TablesHoldingAsync(street)).Should().BeEmpty();
        (await Factory.TablesHoldingAsync(pin)).Should().BeEmpty();
        (await stranger.GetAsync($"{Homes}/search?query=Sunny%20flat")).GetRawText().Should().NotContain(flat.ToString());

        // The profile is closed and says nothing about who it was.
        var closed = await ReadLandlordAsync(landlord);
        closed.Status.Should().Be(LandlordStatus.Closed);
        closed.Identity.DisplayName.Should().Be("Deleted member");
        closed.Slug.Value.Should().Be($"deleted-{landlord:N}");
        closed.Contact.Should().Be(LandlordContact.None);
        closed.ReviewSummary.TotalReviews.Should().Be(1);

        // Its page opens for anybody, as a closed landlord's always has, with a rating and nobody's name on it.
        string[] gone = [.. LandlordsOwnWords, street, pin];
        var profile = await stranger.GetAsync($"{Homes}/landlords/{landlord}");
        profile.GetProperty("displayName").GetString().Should().Be("Deleted member");
        profile.GetRawText().Should().NotContainAny(gone);

        // Everybody who dealt with one can still open it: a title and a rent. Nobody else can.
        foreach (var (reader, home, title) in new[]
                 {
                     (ana, flat, "Sunny flat"), (eve, flat, "Sunny flat"), (ben, studio, "Quiet studio"),
                     (cal, hostel, "Hostel by the park"), (eve, hostel, "Hostel by the park"),
                     (dee, house, "House with a garden"), (gus, loft, "Loft")
                 })
        {
            var page = await reader.GetAsync($"{Homes}/listings/{home}");
            page.GetProperty("title").GetString().Should().Be(title);
            page.GetProperty("price").GetProperty("amount").GetDecimal().Should().Be(15_000m);
            page.GetProperty("status").GetString().Should().Be("Archived");
            page.GetProperty("description").GetString().Should().Be(Closed);
            page.GetProperty("landlord").GetProperty("displayName").GetString().Should().Be("Deleted member");
            page.GetProperty("media").GetArrayLength().Should().Be(0);
            page.GetRawText().Should().NotContainAny(gone);

            (await stranger.Client.GetAsync($"{Homes}/listings/{home}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await ana.PostAsync($"{Homes}/listings/{flat}/viewings", new { message = "Hello?" })).StatusCode
            .Should().Be(HttpStatusCode.NotFound, "opening it is all that is left to do");

        // Their own lists still say where, and why it ended.
        foreach (var (reader, viewing, title) in new[] { (ana, anas, "Sunny flat"), (ben, bens, "Quiet studio") })
        {
            var row = Rows(await reader.GetAsync($"{Homes}/viewings?openOnly=false")).Should().ContainSingle().Subject;
            row.GetProperty("id").GetGuid().Should().Be(viewing);
            row.GetProperty("listingTitle").GetString().Should().Be(title);
            row.GetProperty("status").GetString().Should().Be("Cancelled");
            row.GetProperty("closureReason").GetString().Should().Be(Closed);
            row.GetRawText().Should().NotContain("blue gate");
        }

        var bed = Rows(await cal.GetAsync($"{Homes}/reservations?activeOnly=false")).Should().ContainSingle().Subject;
        bed.GetProperty("id").GetGuid().Should().Be(cals);
        bed.GetProperty("listingTitle").GetString().Should().Be("Hostel by the park");
        bed.GetProperty("status").GetString().Should().Be("Cancelled");
        bed.GetProperty("closureReason").GetString().Should().Be(Closed);
        (await eve.GetAsync($"{Homes}/reservations/{eves}")).GetRawText().Should().Contain("Hostel by the park").And.NotContain("cousin");
        Rows(await eve.GetAsync($"{Homes}/viewings?openOnly=false")).Should().ContainSingle()
            .Which.GetRawText().Should().Contain("Sunny flat").And.NotContain("sister");

        // Two people signed these. One of them leaving the platform ends neither.
        foreach (var (tenant, agreement, title, status) in new[]
                 {
                     (dee, dees, "House with a garden", "Occupied"), (gus, guss, "Loft", "LeaseSigned")
                 })
        {
            var row = Rows(await tenant.GetAsync($"{Homes}/reservations?activeOnly=false")).Should().ContainSingle().Subject;
            row.GetProperty("id").GetGuid().Should().Be(agreement);
            row.GetProperty("listingTitle").GetString().Should().Be(title);
            row.GetProperty("status").GetString().Should().Be(status);
        }

        // What Dee wrote is Dee's. The answer to it was the landlord's.
        var review = await Factory.ReadAsync(db => db.Set<LandlordReview>().AsNoTracking()
            .SingleAsync(row => row.LandlordId == LandlordProfileId.From(landlord)));
        review.Body.Should().Be("Quiet, and warm in July.");
        review.Response.Should().BeNull();

        // Told once each, by the home and never by the landlord. Those who were not waiting for anything were not.
        New(await Factory.NoticesAsync(ana.Id), before[ana.Id]).Should().ContainSingle()
            .Which.Should().Match<MemberNotice>(notice =>
                notice.Title == "Your viewing request has ended"
                && notice.Body == "The landlord of \"Sunny flat\" has closed their account, so nobody can answer your request to "
                    + "view it. It was not a decision about you."
                && notice.Route == $"/housing/{flat}");
        var bensNotices = await Factory.NoticesAsync(ben.Id);
        New(bensNotices, before[ben.Id]).Should().ContainSingle()
            .Which.Should().Match<MemberNotice>(notice =>
                notice.Title == "Viewing cancelled"
                && notice.Body.StartsWith("Your viewing of \"Quiet studio\" on ", StringComparison.Ordinal)
                && notice.Route == $"/housing/{studio}");
        bensNotices.Single(notice => notice.TemplateKey == Reminder).Should().Match<MemberNotice>(
            notice => notice.IsCalledOff && !notice.IsWaiting, "nobody will be there to open the door");
        New(await Factory.NoticesAsync(cal.Id), before[cal.Id]).Should().ContainSingle()
            .Which.Should().Match<MemberNotice>(notice =>
                notice.Title == "Your request has ended"
                && notice.Body == "The landlord of \"Hostel by the park\" has closed their account, so your request for it has "
                    + "ended. It was not a decision about you."
                && notice.Route == $"/housing/{hostel}");

        foreach (var person in new[] { dee, eve, gus })
        {
            (await Factory.NoticesAsync(person.Id)).Should().Equal(before[person.Id]);
        }

        foreach (var boost in boosts)
        {
            (await Factory.PlacementStatusAsync(boost)).Should().Be(
                PlacementStatus.Cancelled, "nobody is served by paid advertising for what cannot be let");
        }

        // The reviewer's sentences went with the rest, and an answer that comes late has nothing to answer.
        await Factory.PublishFactsAsync(
            Approved(checks.Landlord, member), Approved(checks.Flat, member), Approved(checks.Studio, member));
        await Factory.DrainOutboxAsync();

        (await ReadLandlordAsync(landlord)).TrustMark.Should().Be(HousingTrustMark.Unverified);
        (await ReadHomeAsync(flat)).TrustMark.Should().Be(HousingTrustMark.Unverified);
        (await ReadHomeAsync(studio)).TrustMark.Should().Be(HousingTrustMark.Unverified);

        (await Factory.FootprintAsync(member.Id)).Should().Be(footprint);

        var again = await AgainAsync(member);
        again.Outcome("homes other people viewed, asked for or reviewed").Should().Be((ErasureOutcome.Retained, 3));
        again.Outcome("homes another member lives in or signed for").Should().Be((ErasureOutcome.Retained, 2));
        again.Outcome("your landlord profile").Should().Be((ErasureOutcome.Retained, 1));
    }

    [Fact]
    public async Task A_business_keeps_its_name_and_nothing_that_reaches_its_owner()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var landlord = await member.LandlordAsync("Sodnac Lettings", kind: "EstateAgent");
        var flat = await member.HomeAsync("Sunny flat");
        await ana.AskToViewAsync(flat);
        await Factory.DrainOutboxAsync();

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var closed = await ReadLandlordAsync(landlord);
        closed.Status.Should().Be(LandlordStatus.Closed);
        closed.Identity.DisplayName.Should().Be("Sodnac Lettings");
        closed.Identity.LegalName.Should().BeNull();
        closed.Identity.RegistrationNumber.Should().BeNull();
        closed.Bio.Should().BeNull();
        closed.Contact.Should().Be(LandlordContact.None);
        closed.Slug.Value.Should().Be($"deleted-{landlord:N}");

        (await ana.GetAsync($"{Homes}/listings/{flat}")).GetProperty("landlord").GetProperty("displayName").GetString()
            .Should().Be("Sodnac Lettings");

        await AgainAsync(member);
    }

    /// <summary>
    /// The answer to a check, being written down while the account goes. The page it read is not the page that is there
    /// when it saves, so the save is refused; it is delivered again, and by then no page asked for it (see above).
    /// </summary>
    [Fact]
    public async Task An_approval_that_was_being_written_down_meanwhile_is_refused()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var landlord = await member.LandlordAsync("Ama Mensah");
        var flat = await member.HomeAsync("Sunny flat");
        await ana.AskToViewAsync(flat);

        var checks = new { Landlord = Guid.NewGuid(), Flat = Guid.NewGuid() };
        await WithLandlordAsync(landlord, row =>
            row.SubmitForVerification(checks.Landlord, UserId.From(member.Id), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await WithHomeAsync(flat, row =>
            row.SubmitForVerification(checks.Flat, UserId.From(member.Id), DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());
        await Factory.DrainOutboxAsync();

        using var first = Factory.Services.CreateScope();
        using var second = Factory.Services.CreateScope();
        var landlords = first.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var homes = second.ServiceProvider.GetRequiredService<DiasporaDbContext>();
        var readLandlord = await landlords.Set<LandlordProfile>().SingleAsync(row => row.Id == LandlordProfileId.From(landlord));
        var readHome = await homes.Set<HousingListing>().SingleAsync(row => row.Id == HousingListingId.From(flat));

        await Factory.EraseModuleAsync(Module, member.Id);

        var now = DateTimeOffset.UtcNow;
        readLandlord.ApplyVerificationOutcome(HousingVerificationState.Verified, checks.Landlord, "HousingLandlord", reason: null, now);
        readHome.ApplyVerificationOutcome(HousingVerificationState.Verified, checks.Flat, "HousingLandlord", reason: null, now);
        readLandlord.TrustMark.State.Should().Be(HousingVerificationState.Verified);
        readHome.TrustMark.State.Should().Be(HousingVerificationState.Verified);

        foreach (var late in new[] { landlords, homes })
        {
            var saving = () => late.SaveChangesAsync();
            await saving.Should().ThrowAsync<ConcurrencyConflictException>("the page has changed since it was read");
        }

        (await ReadLandlordAsync(landlord)).Should().Match<LandlordProfile>(row =>
            row.TrustMark == HousingTrustMark.Unverified && row.Slug.Value == $"deleted-{landlord:N}");
        (await ReadHomeAsync(flat)).Should().Match<HousingListing>(row =>
            row.TrustMark == HousingTrustMark.Unverified && row.Slug.Value == $"closed-{flat:N}");
    }

    // ── What is kept as it is ────────────────────────────────────────────────────────────────

    /// <summary>
    /// One taken down for review waits for the answer, and so does whoever lets it. One removed for good has had its
    /// answer, and goes like any other.
    /// </summary>
    [Fact]
    public async Task What_a_moderator_is_looking_at_is_closed_to_seekers_and_otherwise_left()
    {
        var member = await PersonAsync();
        var ana = await PersonAsync();
        var landlord = await member.LandlordAsync("Ama Mensah");

        var hidden = await member.HomeAsync("Sunny flat");
        var anas = await ana.AskToViewAsync(hidden);
        var removed = await member.HomeAsync("Quiet studio");
        var untouched = await member.HomeAsync("Annexe");
        await WithHomeAsync(hidden, row => row.Hide("Asks for a deposit before the viewing.", UserId.New(), DateTimeOffset.UtcNow));
        await WithHomeAsync(removed, row => row.Suspend("Not theirs to let.", UserId.New(), DateTimeOffset.UtcNow));
        await Factory.DrainOutboxAsync();
        var evidence = await Factory.FilesAsync(
            [.. (await ReadHomeAsync(hidden)).MediaReferences.Select(photo => photo.MediaId)]);
        var told = await Factory.NoticesAsync(ana.Id);

        var preview = await Factory.PreviewModuleAsync(Module, member.Id);
        preview.Outcome("homes and a landlord profile under review").Should().Be((ErasureOutcome.Retained, 2));
        preview.Outcome("homes nobody else asked about").Should().Be((ErasureOutcome.Deleted, 2));
        preview.Outcome("your landlord profile").Should().Be((ErasureOutcome.NothingHeld, 0), "it is counted with what is under review");

        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, member.Id));

        var kept = await ReadHomeAsync(hidden);
        kept.Status.Should().Be(HousingListingStatus.Archived, "nobody is left to answer");
        kept.ModerationState.Should().Be(HousingModerationState.Hidden);
        kept.Description.Body.Should().Contain("Ring Ama");
        kept.Address.Line1.Should().NotBeNull("whether it is theirs to let may be what the review is about");

        // Media is asked next, and leaves a photo that is on something. This one still is.
        await Factory.EraseModuleAsync("Media", member.Id);
        (await Factory.FilesAsync([.. (await ReadHomeAsync(hidden)).MediaReferences.Select(photo => photo.MediaId)]))
            .Should().Equal(evidence);
        (await Factory.StoredAsync(evidence)).Should().Be(1);

        var closed = await ReadLandlordAsync(landlord);
        closed.Status.Should().Be(LandlordStatus.Closed);
        closed.Contact.PhoneNumber.Should().Be("+23052501234", "how to reach them may be what the review is about");
        (await CountAsync<HousingListing>(row =>
            row.Id == HousingListingId.From(removed) || row.Id == HousingListingId.From(untouched))).Should().Be(0);

        // Ana still hears that nobody will answer; what a moderator took down does not open for her.
        (await ReadViewingAsync(anas)).Status.Should().Be(HousingViewingStatus.Cancelled);
        await Factory.DrainOutboxAsync();
        New(await Factory.NoticesAsync(ana.Id), told).Should().ContainSingle().Which.Title.Should().Be("Your viewing request has ended");
        (await ana.Client.GetAsync($"{Homes}/listings/{hidden}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await AgainAsync(member);
    }

    /// <summary>
    /// One member may report a home once, and a unique index says so: two erased members who reported the same one must
    /// not become the same nobody.
    /// </summary>
    [Fact]
    public async Task A_report_stays_word_for_word_and_no_longer_says_whose_it_is()
    {
        var (first, second) = (await PersonAsync(), await PersonAsync());
        var kofi = await PersonAsync();
        await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var flat = await kofi.HomeAsync("Sunny flat");
        var listing = HousingListingId.From(flat);

        await first.ReportHomeAsync(flat, "He asked me for a deposit before I had seen it.");
        await second.ReportHomeAsync(flat, "Asked for a deposit.");

        var preview = await Factory.PreviewModuleAsync(Module, first.Id);
        preview.Outcome("home reports you filed").Should().Be((ErasureOutcome.Retained, 1));
        preview.ShouldMatchErasure(await Factory.EraseModuleAsync(Module, first.Id));
        await Factory.EraseModuleAsync(Module, second.Id);

        var reports = await ReportsAsync(listing);
        reports.Select(row => row.Detail).Should().BeEquivalentTo(
            "He asked me for a deposit before I had seen it.", "Asked for a deposit.");
        reports.Should().OnlyContain(row => row.IsReporterForgotten && row.IsOpen);
        reports.Select(row => $"{row.CreatedBy} {row.ModifiedBy}").Should().NotContain(stamps =>
            stamps.Contains(first.Id.ToString()) || stamps.Contains(second.Id.ToString()));

        (await Factory.EraseModuleAsync(Module, first.Id)).ShouldHoldNothing();

        // The decision comes afterwards. It answers all three, and announces the one that somebody still filed.
        var living = await PersonAsync();
        await living.ReportHomeAsync(flat, "Asked me for a deposit as well.");
        reports = await ReportsAsync(listing);

        await Factory.PublishFactsAsync(new ModerationActionTakenIntegrationEvent
        {
            CaseId = Guid.NewGuid(),
            DecisionId = Guid.NewGuid(),
            ContentType = ModerationContentTypes.HousingListing,
            ContentId = flat,
            Area = "housing",
            OwnerUserId = kofi.Id,
            Outcome = "Remove",
            ReasonCode = "AsksForDeposits",
            ReasonLabel = "Asks for deposits",
            Note = "Asked three people for a deposit.",
            DecidedByUserId = Guid.NewGuid(),
            ModuleReportIds = [.. reports.Select(row => row.Id.Value)],
            TakenAt = DateTimeOffset.UtcNow
        });
        await Factory.DrainOutboxAsync();

        (await ReportsAsync(listing)).Should().HaveCount(3).And.OnlyContain(row => row.Status == HousingReportStatus.Upheld);
        (await Factory.ReadAsync(db => db.Set<OutboxMessage>().AsNoTracking()
                .Where(row => row.EventType.Contains("ContentReportUpheld") && row.Payload.Contains(flat.ToString()))
                .Select(row => row.Payload)
                .ToListAsync()))
            .Should().ContainSingle("whoever filed one is paid for it, and nobody is paid for the other two")
            .Which.Should().Contain(living.Id.ToString());
    }

    // ── Outside an erasure ───────────────────────────────────────────────────────────────────

    /// <summary>
    /// Every ending of a request for a home, and not only an erasure's. The last is one whose home its landlord deleted
    /// in the meantime: it could not be ended at all, because the units went back through a home nobody could find.
    /// </summary>
    [Fact]
    public async Task What_ends_a_request_for_a_home_reaches_the_one_who_did_not_end_it()
    {
        var kofi = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        var (cal, dee) = (await PersonAsync(), await PersonAsync());
        await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var hostel = await kofi.HomeAsync("Hostel by the park", units: 3);
        var cottage = await kofi.HomeAsync("Cottage");

        var anas = await ana.AskForHomeAsync(hostel);
        var bens = await ben.AskForHomeAsync(hostel);
        var cals = await cal.AskForHomeAsync(hostel);
        await kofi.MoveRequestAsync(cals, "Accept");
        var dees = await dee.AskForHomeAsync(cottage);
        (await kofi.Client.DeleteAsync($"{Homes}/listings/{cottage}")).IsSuccessStatusCode.Should().BeTrue();
        await Factory.DrainOutboxAsync();
        (await ReadHomeAsync(hostel)).Availability.AvailableUnits.Should().Be(0);

        var people = new[] { kofi, ana, ben, cal, dee };
        var before = new Dictionary<Guid, List<MemberNotice>>();

        foreach (var person in people)
        {
            before[person.Id] = await Factory.NoticesAsync(person.Id);
        }

        await ana.MoveRequestAsync(anas, "Cancel", "I found a place nearer.");
        await kofi.MoveRequestAsync(bens, "Decline", "The last tenant is staying.");
        await kofi.MoveRequestAsync(cals, "Cancel", "The roof fell in.");
        await dee.MoveRequestAsync(dees, "Cancel");
        await Factory.DrainOutboxAsync();

        var news = new Dictionary<Guid, List<string>>();

        foreach (var person in people)
        {
            news[person.Id] = New(await Factory.NoticesAsync(person.Id), before[person.Id]).ConvertAll(notice => notice.Body);
        }

        news[kofi.Id].Should().BeEquivalentTo(
            "A member has withdrawn their request for \"Hostel by the park\", so you no longer need to hold it for them.",
            "A member has withdrawn their request for \"Cottage\", so you no longer need to hold it for them.");
        news[ana.Id].Should().BeEmpty("their own withdrawal is not news to them");
        news[dee.Id].Should().BeEmpty();
        news[ben.Id].Should().ContainSingle().Which.Should().Contain("(Declined)");
        news[cal.Id].Should().ContainSingle().Which.Should().Contain("(Cancelled)");

        (await ReadHomeAsync(hostel)).Availability.Should().Match<HousingAvailability>(row =>
            row.AvailableUnits == 3 && row.ReservedUnits == 0);
        (await ReadHomeAsync(cottage)).Should().Match<HousingListing>(row => row.IsDeleted && row.Availability.ReservedUnits == 0);
    }

    /// <summary>The outbox delivers at least once: what a second delivery of the same fact may write is nothing.</summary>
    [Fact]
    public async Task The_same_ending_delivered_twice_tells_somebody_once()
    {
        var kofi = await PersonAsync();
        var ana = await PersonAsync();

        var withdrawn = new ReservationCancelledIntegrationEvent
        {
            ReservationId = Guid.NewGuid(),
            ListingId = Guid.NewGuid(),
            LandlordId = Guid.NewGuid(),
            SeekerUserId = ana.Id,
            Units = 1,
            RemainingUnits = 1,
            Outcome = "Cancelled",
            CancelledBy = ana.Id,
            CancelledAt = DateTimeOffset.UtcNow,
            LandlordUserId = kofi.Id,
            ListingTitle = "Sunny flat"
        };
        var closed = withdrawn with
        {
            EventId = Guid.NewGuid(), ReservationId = Guid.NewGuid(), CancelledBy = null, LandlordClosed = true
        };

        for (var delivery = 0; delivery < 2; delivery++)
        {
            await Factory.DeliverAsync(withdrawn);
            await Factory.DeliverAsync(closed);
        }

        (await Factory.NoticesAsync(kofi.Id)).Where(notice => notice.TemplateKey.StartsWith("housing.", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Title.Should().Be("Request withdrawn");
        (await Factory.NoticesAsync(ana.Id)).Where(notice => notice.TemplateKey.StartsWith("housing.", StringComparison.Ordinal))
            .Should().ContainSingle().Which.Title.Should().Be("Your request has ended");
    }

    /// <summary>
    /// A landlord who only took a home off the market: their visitors' lists opened on "not found" for that as well.
    /// Opening it is all that comes back.
    /// </summary>
    [Fact]
    public async Task An_archived_home_opens_for_whoever_viewed_it_or_asked_for_it()
    {
        var kofi = await PersonAsync();
        var (ana, ben) = (await PersonAsync(), await PersonAsync());
        var stranger = await PersonAsync();
        await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var flat = await kofi.HomeAsync("Sunny flat", units: 2);

        await kofi.CancelViewingAsync(await ana.AskToViewAsync(flat));
        await kofi.MoveRequestAsync(await ben.AskForHomeAsync(flat), "Decline");
        await ListingsTestDriver.DataAsync(await kofi.PostAsync($"{Homes}/listings/{flat}/archive", new { reason = "Not letting now." }));

        foreach (var seeker in new[] { ana, ben })
        {
            var page = await seeker.GetAsync($"{Homes}/listings/{flat}");
            page.GetProperty("title").GetString().Should().Be("Sunny flat");
            page.GetProperty("acceptsViewings").GetBoolean().Should().BeFalse();
            page.GetProperty("acceptsReservations").GetBoolean().Should().BeFalse();
        }

        foreach (var reader in new[] { stranger.Client, Factory.CreateClient() })
        {
            (await reader.GetAsync($"{Homes}/listings/{flat}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        (await ben.PostAsync($"{Homes}/listings/{flat}/reservations", new { units = 1 })).StatusCode
            .Should().Be(HttpStatusCode.NotFound);

        // Taken down is another matter: that is a decision about the home, and it holds for everybody.
        await WithHomeAsync(flat, row => row.Hide("Under review.", UserId.New(), DateTimeOffset.UtcNow));

        (await ana.Client.GetAsync($"{Homes}/listings/{flat}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    /// <summary>
    /// Paid for by the week, and shown wherever homes are: nothing told Financial that one was deleted or archived, so
    /// it went on being shown, and counted, for a home nobody could open.
    /// </summary>
    [Fact]
    public async Task A_promotion_ends_when_its_home_is_deleted_or_archived()
    {
        var kofi = await PersonAsync();
        await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var (deleted, archived, letting) = (await kofi.HomeAsync("Cottage"), await kofi.HomeAsync("Loft"), await kofi.HomeAsync("Annexe"));
        await Factory.DrainOutboxAsync();

        var ofDeleted = await Factory.BoostAsync(MonetizationSubjectType.HousingListing, deleted, kofi.Id);
        var ofArchived = await Factory.BoostAsync(MonetizationSubjectType.HousingListing, archived, kofi.Id);
        var ofLetting = await Factory.BoostAsync(MonetizationSubjectType.HousingListing, letting, kofi.Id);

        (await kofi.Client.DeleteAsync($"{Homes}/listings/{deleted}")).IsSuccessStatusCode.Should().BeTrue();
        await ListingsTestDriver.DataAsync(await kofi.PostAsync($"{Homes}/listings/{archived}/archive", new { reason = "Not letting now." }));
        await Factory.DrainOutboxAsync();

        (await Factory.PlacementStatusAsync(ofDeleted)).Should().Be(PlacementStatus.Cancelled);
        (await Factory.PlacementStatusAsync(ofArchived)).Should().Be(PlacementStatus.Cancelled);
        (await Factory.PlacementStatusAsync(ofLetting)).Should().Be(PlacementStatus.Active, "that one is still to let");
    }

    // ── The export ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Export_gives_back_both_sides_and_withholds_where_somebody_else_lives()
    {
        var member = await PersonAsync();
        var kofi = await PersonAsync();
        var ana = await PersonAsync();

        // Looking, at somebody else's.
        var kofis = await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var studio = await kofi.HomeAsync("Quiet studio", units: 2);
        var visit = await member.AskToViewAsync(studio);
        await kofi.AgreeAsync(visit, DateTimeOffset.UtcNow.AddDays(4));
        await member.CancelViewingAsync(visit, "I have to work that day.");
        await member.ReviewLandlordAsync(kofis, await member.RentAsync(kofi, studio), 3, "Late with repairs, but fair.");
        await member.ReportHomeAsync(studio, "The photos are of another flat.");
        await member.WriteAboutPlaceAsync("The market on the corner starts at five.");
        var kofisInsight = await kofi.WriteAboutPlaceAsync("Kofi says the buses run all night.");
        await ApproveAsync(kofisInsight);
        await member.AgreeWithAsync(kofisInsight);

        // Letting, to somebody else.
        await member.LandlordAsync("Ama Mensah");
        var flat = await member.HomeAsync("Sunny flat", units: 2);
        var asked = await ana.AskToViewAsync(flat);
        await member.AgreeAsync(asked, DateTimeOffset.UtcNow.AddDays(5));
        await member.MoveRequestAsync(await ana.AskForHomeAsync(flat), "Decline", "My cousin wants it.");
        await WithHomeAsync(flat, row => Refuse(row, member, Guid.NewGuid()));
        await Factory.DrainOutboxAsync();

        var sections = await Factory.ExportModuleAsync(Module, member.Id);

        var landlord = sections.Records("landlord profile").Should().ContainSingle().Subject;
        Fields(landlord, "name", "phone", "registrationNumber").Should().Equal("Ama Mensah", "+23052501234", "MU-123456");

        var home = sections.Records("your homes").Should().ContainSingle().Subject;
        Fields(home, "title", "addressLine1", "postalCode").Should().Equal("Sunny flat", "14 Avenue des Capucines", "72249");
        Fields(home, "latitude", "longitude").Should().Equal(-20.2653, 57.4791);
        Fields(home, "verification", "verificationReason").Should().Equal("Rejected", "The deeds name somebody else.");

        var visited = sections.Records("viewings you asked for").Should().ContainSingle().Subject;
        Fields(visited, "home", "status", "yourReason", "yourMessage", "whereYouAskedThemToMeet").Should().Equal(
            "Quiet studio", "Cancelled", "I have to work that day.", "Could I come round on Saturday? I am on 5712 9876.", null);

        var received = sections.Records("viewings of your homes").Should().ContainSingle().Subject;
        Fields(received, "home", "whereYouAskedThemToMeet").Should().Equal("Sunny flat", "The blue gate behind the pharmacy");
        received["yourMessage"].Should().BeNull("those are the words of whoever asked");

        var rented = sections.Records("requests you made for a home").Should().ContainSingle().Subject;
        Fields(rented, "home", "status", "agreedRent").Should().Equal("Quiet studio", "Occupied", 14_000m);
        var refused = sections.Records("requests for your homes").Should().ContainSingle().Subject;
        Fields(refused, "home", "yourReason", "yourMessage").Should().Equal("Sunny flat", "My cousin wants it.", null);

        (sections.Records("reviews you wrote about landlords").Should().ContainSingle().Which)["review"].Should().Be("Late with repairs, but fair.");
        (sections.Records("home reports you filed").Should().ContainSingle().Which)["detail"].Should().Be("The photos are of another flat.");
        (sections.Records("what you wrote about neighbourhoods").Should().ContainSingle().Which)["insight"].Should().Be("The market on the corner starts at five.");
        var agreed = sections.Records("what other people wrote about neighbourhoods that you agreed with").Should().ContainSingle().Subject;
        Fields(agreed, "place", "about").Should().Equal("Sodnac", "Noise");

        sections.Where(section => section.WithheldReason != null).Select(section => section.DataSet).Should().Equal(
            "where you were asked to meet",
            "moderation notes on your homes",
            "report counts and moderation state of your homes",
            "moderators' notes on the reports you filed");

        // Neither what the others wrote, nor who they are.
        sections.AllValues().Should().NotContain(value =>
            value.Contains("buses run", StringComparison.Ordinal)
            || value.Contains("Kofi", StringComparison.Ordinal)
            || value.Contains(kofi.Id.ToString(), StringComparison.OrdinalIgnoreCase)
            || value.Contains(ana.Id.ToString(), StringComparison.OrdinalIgnoreCase));
        sections.AllKeys().Should().NotContain(key =>
            key.Contains("moderation", StringComparison.OrdinalIgnoreCase)
            || key.Contains("resolution", StringComparison.OrdinalIgnoreCase)
            || key.Contains("reportCount", StringComparison.OrdinalIgnoreCase)
            || key.Contains("seeker", StringComparison.OrdinalIgnoreCase));

        (await Factory.ExportAccountAsync(member.Id)).ModulesWithoutExportProvider.Should().NotContain(Module);
    }

    /// <summary>
    /// What an erasure clears is gone for good, so whoever it was about must have been able to take it along. Every
    /// field that changes is held against the download, and the ones that are not in it are named here with the reason.
    /// </summary>
    [Fact]
    public async Task Whatever_is_cleared_was_in_the_download()
    {
        var member = await PersonAsync();
        var (kofi, ana, ben) = (await PersonAsync(), await PersonAsync(), await PersonAsync());

        // A profile and a home with something in every field, and what they answered to people who wanted it.
        var landlord = await member.LandlordAsync("Ama Mensah");
        var flat = await member.HomeAsync("Sunny flat", units: 3);
        await WithHomeAsync(flat, home =>
        {
            home.SetStayPolicy(
                    StayPolicy.Create(true, true, isSharedAccommodation: true, isLookingForRoommate: true).Value, baseRevision: null)
                .IsSuccess.Should().BeTrue();
            home.SetRoommatePreferences(RoommatePreferences.Create(minimumAge: 25, languages: ["mfe"]).Value, baseRevision: null)
                .IsSuccess.Should().BeTrue();
            home.SetAmenities([HousingAmenityAssignment.Create("wifi", "The code is on the fridge")], baseRevision: null)
                .IsSuccess.Should().BeTrue();
            home.SetProviderReferences([HousingProviderReference.Create(Guid.NewGuid(), "Rose Hill Movers", "letting agent")])
                .IsSuccess.Should().BeTrue();
            home.SetGuideReferences([HousingGuideReference.Create(Guid.NewGuid(), "Renting on the island", "renting", 1)])
                .IsSuccess.Should().BeTrue();
            Refuse(home, member, Guid.NewGuid());
        });
        await WithLandlordAsync(landlord, row => Refuse(row, member, Guid.NewGuid()));
        var viewing = await ana.AskToViewAsync(flat);
        await member.AgreeAsync(viewing, DateTimeOffset.UtcNow.AddDays(4));
        await member.CancelViewingAsync(viewing, "My sister is moving in.");
        var request = await ben.AskForHomeAsync(flat);
        await member.MoveRequestAsync(request, "Decline", "My cousin wants it.");
        await ben.ReviewLandlordAsync(landlord, await ben.RentAsync(member, flat), 4, "Quiet, and warm in July.");
        await WithReviewAsync(landlord, review => review.Respond("Thank you! Ring Ama any time.", DateTimeOffset.UtcNow));

        // And somewhere they live themselves, which its landlord keeps.
        await kofi.LandlordAsync("Kofi's Lets", kind: "EstateAgent");
        var tenancy = await member.RentAsync(kofi, await kofi.HomeAsync("Quiet studio"));
        await Factory.DrainOutboxAsync();

        var given = (await Factory.ExportModuleAsync(Module, member.Id)).AllValues().ToHashSet(StringComparer.Ordinal);
        var before = await HeldAsync();
        await Factory.EraseModuleAsync(Module, member.Id);
        var after = await HeldAsync();

        var cleared = before.Where(field => after.GetValueOrDefault(field.Key) != field.Value).ToList();
        cleared.Should().HaveCountGreaterThan(40, "or this has looked at nothing");

        // The number Trust files a check under, which says nothing about anybody.
        cleared.Where(field => !given.Contains(field.Value)).Select(field => field.Key).Should().BeEquivalentTo(
            "LandlordProfile.TrustMark.VerificationId", "HousingListing.TrustMark.VerificationId");

        async Task<Dictionary<string, string>> HeldAsync()
        {
            Dictionary<string, string>[] rows =
            [
                await Factory.FieldsAsync<LandlordProfile>(row => row.Id == LandlordProfileId.From(landlord)),
                await Factory.FieldsAsync<HousingListing>(row => row.Id == HousingListingId.From(flat)),
                await Factory.FieldsAsync<HousingViewing>(row => row.Id == HousingViewingId.From(viewing)),
                await Factory.FieldsAsync<LandlordReview>(row => row.LandlordId == LandlordProfileId.From(landlord)),
                Named("Declined", await Factory.FieldsAsync<HousingReservation>(row => row.Id == HousingReservationId.From(request))),
                Named("Lived in", await Factory.FieldsAsync<HousingReservation>(row => row.Id == HousingReservationId.From(tenancy)))
            ];

            return rows.SelectMany(fields => fields).ToDictionary(field => field.Key, field => field.Value, StringComparer.Ordinal);
        }

        static Dictionary<string, string> Named(string which, Dictionary<string, string> fields) =>
            fields.ToDictionary(field => $"{which}: {field.Key}", field => field.Value, StringComparer.Ordinal);
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    /// <summary>A second run: everything it can still do is done, and what it keeps it reports as it did.</summary>
    private async Task<IReadOnlyList<ErasureResult>> AgainAsync(ListingPerson member)
    {
        var again = await Factory.EraseModuleAsync(Module, member.Id);

        again.Where(result => !KeptDataSets.Contains(result.DataSet)).ToList().ShouldHoldNothing();

        return again;
    }

    private static void ShouldAlwaysSayWhy(IReadOnlyList<ErasureResult> preview) =>
        preview.Should().OnlyContain(
            result => result.Outcome != ErasureOutcome.Retained || !string.IsNullOrWhiteSpace(result.Reason),
            "whatever is kept says why");

    /// <summary>What has arrived since. A reminder that was taken back is an old message with a new state.</summary>
    private static List<MemberNotice> New(List<MemberNotice> now, List<MemberNotice> before) =>
        now.Where(notice => !before.Exists(old => old.Id == notice.Id)).ToList();

    private static VerificationApprovedIntegrationEvent Approved(Guid verification, ListingPerson asker) => new()
    {
        VerificationId = verification,
        UserId = asker.Id,
        VerificationType = "HousingLandlord",
        Partial = false,
        ApprovedAt = DateTimeOffset.UtcNow.AddMinutes(1)
    };

    private static void Refuse(LandlordProfile landlord, ListingPerson asker, Guid verification)
    {
        var now = DateTimeOffset.UtcNow;

        landlord.SubmitForVerification(verification, UserId.From(asker.Id), now).IsSuccess.Should().BeTrue();
        landlord.ApplyVerificationOutcome(
            HousingVerificationState.Rejected, verification, badge: null, "The certificate has been altered.", now);
        landlord.TrustMark.Reason.Should().NotBeNull();
    }

    private static void Refuse(HousingListing home, ListingPerson asker, Guid verification)
    {
        var now = DateTimeOffset.UtcNow;

        home.SubmitForVerification(verification, UserId.From(asker.Id), now).IsSuccess.Should().BeTrue();
        home.ApplyVerificationOutcome(
            HousingVerificationState.Rejected, verification, badge: null, "The deeds name somebody else.", now);
        home.TrustMark.Reason.Should().NotBeNull();
    }

    /// <summary>
    /// A neighbourhood two members have written about, both published. Straight to the tables: one written over HTTP is
    /// about a point, and belongs to no neighbourhood that keeps a count.
    /// </summary>
    private async Task<(Guid Id, Guid Members, Guid Rivals)> NeighbourhoodAsync(ListingPerson member, ListingPerson rival)
    {
        var (area, run, now) = (Guid.NewGuid(), Guid.NewGuid().ToString("N")[..8], DateTimeOffset.UtcNow);
        var profile = NeighborhoodProfile.Create(
            NeighborhoodProfileId.New(), area, "MU", $"Sodnac {run}", $"sodnac-{run}", now).Value;
        profile.SetApprovedInsightCount(2);

        NeighborhoodInsight Written(ListingPerson author, string body)
        {
            var insight = NeighborhoodInsight.Submit(
                NeighborhoodInsightId.New(), profile.Id, area, UserId.From(author.Id), NeighborhoodInsightCategory.Noise, body,
                "quiet after ten", now).Value;
            insight.Approve(UserId.New(), null, now).IsSuccess.Should().BeTrue();

            return insight;
        }

        var (members, rivals) = (Written(member, "The market starts at five."), Written(rival, "Quiet after ten."));

        await Factory.ChangeAsync(db =>
        {
            db.AddRange(profile, members, rivals);

            return Task.CompletedTask;
        });

        return (area, members.Id.Value, rivals.Id.Value);
    }

    private Task ApproveAsync(Guid insight) =>
        Factory.ChangeAsync(async db =>
            (await db.Set<NeighborhoodInsight>().SingleAsync(row => row.Id == NeighborhoodInsightId.From(insight)))
                .Approve(UserId.New(), null, DateTimeOffset.UtcNow).IsSuccess.Should().BeTrue());

    private Task WithLandlordAsync(Guid id, Action<LandlordProfile> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<LandlordProfile>().SingleAsync(row => row.Id == LandlordProfileId.From(id))));

    private Task WithHomeAsync(Guid id, Action<HousingListing> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<HousingListing>().SingleAsync(row => row.Id == HousingListingId.From(id))));

    private Task WithReviewAsync(Guid landlord, Action<LandlordReview> change) =>
        Factory.ChangeAsync(async db =>
            change(await db.Set<LandlordReview>().SingleAsync(row => row.LandlordId == LandlordProfileId.From(landlord))));

    private Task<HousingListing> ReadHomeAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<HousingListing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == HousingListingId.From(id)));

    private Task<List<HousingListing>> HomesOfAsync(Guid landlord) =>
        Factory.ReadAsync(db => db.Set<HousingListing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .Where(row => row.LandlordId == LandlordProfileId.From(landlord))
            .ToListAsync());

    private Task<LandlordProfile> ReadLandlordAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<LandlordProfile>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(row => row.Id == LandlordProfileId.From(id)));

    private Task<HousingViewing> ReadViewingAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<HousingViewing>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .SingleAsync(row => row.Id == HousingViewingId.From(id)));

    private Task<NeighborhoodInsight> ReadInsightAsync(Guid id) =>
        Factory.ReadAsync(db => db.Set<NeighborhoodInsight>().IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(row => row.Id == NeighborhoodInsightId.From(id)));

    private Task<List<HousingReservation>> RequestsOfAsync(Guid seeker) =>
        Factory.ReadAsync(db => db.Set<HousingReservation>().IgnoreQueryFilters().AsNoTracking().AsSplitQuery()
            .Where(row => row.SeekerUserId == UserId.From(seeker))
            .ToListAsync());

    private Task<List<HousingReport>> ReportsAsync(HousingListingId home) =>
        Factory.ReadAsync(db => db.Set<HousingReport>().AsNoTracking().Where(row => row.ListingId == home).ToListAsync());

    private Task<int> CountAsync<TRow>(Expression<Func<TRow, bool>> which)
        where TRow : class =>
        Factory.ReadAsync(db => db.Set<TRow>().IgnoreQueryFilters().CountAsync(which));

    /// <summary>A list that is the answer itself, and not a page of one.</summary>
    private static List<JsonElement> Rows(JsonElement answer) => [.. answer.EnumerateArray()];

    /// <summary>Some of what one record in an export says, in the order it is asked for.</summary>
    private static object?[] Fields(IReadOnlyDictionary<string, object?> record, params string[] names) =>
        [.. names.Select(name => record[name])];
}
