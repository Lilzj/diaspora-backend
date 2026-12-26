using System.Net.Http.Json;
using Diaspora.Modules.Community.Domain.Comments;
using Diaspora.Modules.Community.Domain.Identifiers;
using Diaspora.Modules.Community.Domain.Posts;
using Diaspora.Modules.CommunityLife.Domain.CommunityEvents;
using Diaspora.Modules.CommunityLife.Domain.Identifiers;
using Diaspora.Modules.CommunityLife.Domain.Organizations;
using Diaspora.Modules.Guides.Domain.Guides;
using Diaspora.Modules.Guides.Domain.Identifiers;
using Diaspora.Modules.Guides.Domain.Intelligence;
using Diaspora.Modules.Housing.Domain.Identifiers;
using Diaspora.Modules.Housing.Domain.Listings;
using Diaspora.Modules.Jobs.Domain.Identifiers;
using Diaspora.Modules.Jobs.Domain.Postings;
using Diaspora.Modules.Marketplace.Domain.Listings;
using Diaspora.Modules.Providers.Domain.Identifiers;
using Diaspora.Modules.Providers.Domain.Providers;
using FluentAssertions;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;
using static Diaspora.IntegrationTests.Common.PagePicturesTestDriver;
using GuideId = Diaspora.Modules.Guides.Domain.Identifiers.GuideId;
using MarketplaceListingId = Diaspora.SharedKernel.Identity.MarketplaceListingId;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// One page of every kind that staff can take down, made over HTTP the way a member makes it (24 Dec 2026): where it
/// opens, how it is put up, and how it goes and comes back. For the suites that ask what opens and closes with a page.
/// </summary>
public abstract class PublishedPagesTestBase : PageReadersTestBase
{
    protected const string Community = "/api/v1/community";

    private const string Intelligence = "/api/v1/intelligence";

    /// <summary>Who decides about what members report, and so opens what is closed to everybody else.</summary>
    protected const string Staff = "staff";

    /// <summary>Every such kind, by the name Community gives it, and where it opens.</summary>
    protected static readonly IReadOnlyDictionary<string, string> Pages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["post"] = $"{Posts}/",
        ["event"] = $"{Life}/events/",
        ["guide"] = $"{Guides}/",
        ["notice"] = $"{Intelligence}/notices/",
        ["housing"] = $"{Housing}/listings/",
        ["marketplace"] = $"{Marketplace}/listings/",
        ["provider"] = "/api/v1/providers/",
        ["organization"] = $"{Life}/organizations/",
        ["job"] = $"{Jobs}/"
    };

    protected PublishedPagesTestBase(CustomWebApplicationFactory factory) : base(factory) { }

    /// <summary>A route with <c>{0}</c> in the place of the identifier, for this one.</summary>
    protected static string AddressOf(string path, Guid id)
    {
        ArgumentNullException.ThrowIfNull(path);

        return path.Replace("{0}", id.ToString(), StringComparison.Ordinal);
    }

    // ── People, and what they put up ─────────────────────────────────────────────────────────

    /// <summary>A member with nothing to do with a page, and a moderator. What is asked here takes an account.</summary>
    protected async Task<Reader[]> SignedInAsync() => (await OthersAsync())[..2];

    /// <summary>Whoever puts up a page of this kind. An official notice is put up by an administrator.</summary>
    protected async Task<ListingPerson> OwnerAsync(string kind) =>
        kind == "notice" ? Factory.Person((await SignInAsRoleAsync("Admin")).Auth) : await PersonAsync();

    protected async Task<Guid> PublishAsync(ListingPerson owner, string kind) => kind switch
    {
        "post" => await owner.PublishPostAsync("The market is open until six."),
        "event" => await owner.PublishEventAsync("Ama Mensah"),
        "guide" => await owner.PublishGuideAsync("Renewing a passport"),
        "notice" => await PublishNoticeAsync(owner, await DraftAsync(owner, kind)),
        "housing" => await owner.PublishHomeAsync("Two rooms by the harbour"),
        "marketplace" => await owner.PublishListingAsync("A red bicycle"),
        "provider" => await owner.PublishBusinessAsync("12 Harbour Street"),
        "organization" => await owner.PublishOrganisationAsync("Ama Mensah"),
        "job" => await owner.PublishJobAsync("Night nurse"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No page of this kind is put up here.")
    };

    protected async Task<Guid> DraftAsync(ListingPerson owner, string kind)
    {
        switch (kind)
        {
            case "post":
                return (await owner.PostWithPhotoAsync(publish: false)).Id;
            case "event":
                return (await owner.EventAsync(publish: false)).Id;
            case "guide":
                return (await owner.GuideAsync(publish: false)).Id;
            case "notice":
                return await DraftNoticeAsync(owner);
            case "housing":
                await owner.LandlordAsync("Ama Lets");
                return await owner.HomeAsync("Two rooms by the harbour", publish: false);
            case "marketplace":
                await owner.SellerAsync("Ama's Attic");
                return await owner.ItemAsync("A red bicycle", publish: false);
            case "organization":
                return (await owner.OrganizationAsync(publish: false)).Id;
            case "job":
                return await (await owner.HiringEmployerAsync()).JobAsync(publish: false);
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "No draft of this kind is made here.");
        }
    }

    /// <summary>A notice with a source, from an office that was checked. Checking one is Trust's own test.</summary>
    private async Task<Guid> DraftNoticeAsync(ListingPerson editor)
    {
        var office = await editor.MakeAsync(
            $"{Intelligence}/authorities",
            new { countryCode = "MU", name = $"Passport Office {Guid.NewGuid():N}", authorityType = "ImmigrationDepartment" },
            "issuingAuthorityId");
        await ChangeAsync<IssuingAuthority>(
            row => row.Id == IssuingAuthorityId.From(office), row => row.ApplyVerification(true, DateTimeOffset.UtcNow));

        var notice = (await DataAsync(await editor.PostAsync($"{Intelligence}/notices", new
        {
            countryCode = "MU",
            categoryKey = "visa-advisories",
            authorityId = office,
            title = "New opening hours",
            summary = "The office opens at eight from 1 April.",
            content = "The office opens at eight from 1 April, and closes at three.",
            severity = "Informational"
        }))).GetProperty("card").GetProperty("officialNoticeId").GetGuid();
        await DataAsync(await editor.Client.PutAsJsonAsync(
            Pages["notice"] + notice,
            new { referenceNumber = "PO/2026/014", sourceUrl = "https://immigration.example.gov/circulars/14" },
            JsonOptions));

        return notice;
    }

    private static async Task<Guid> PublishNoticeAsync(ListingPerson editor, Guid notice)
    {
        await editor.SendAsync($"{Pages["notice"]}{notice}/submit", new { });
        await editor.SendAsync($"{Pages["notice"]}{notice}/verify", new { approved = true, note = "Checked against the gazette." });
        await editor.SendAsync($"{Pages["notice"]}{notice}/publish", new { });

        return notice;
    }

    // ── What staff decide ────────────────────────────────────────────────────────────────────

    /// <summary>A notice is the platform's own, so staff archive it.</summary>
    protected async Task TakeDownAsync(ListingPerson owner, string kind, Guid page)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var now = DateTimeOffset.UtcNow;

        switch (kind)
        {
            case "post":
                await ChangeAsync<CommunityPost>(
                    row => row.Id == CommunityPostId.From(page),
                    row => row.HidePendingReview().IsSuccess.Should().BeTrue());
                break;
            case "event":
                await ChangeAsync<CommunityEvent>(
                    row => row.Id == CommunityEventId.From(page), row => row.Hide("Reported.", null, now));
                break;
            case "guide":
                await ChangeAsync<Guide>(
                    row => row.Id == GuideId.From(page),
                    row => row.Hide("Reported.", null, now).IsSuccess.Should().BeTrue());
                break;
            case "housing":
                await ChangeAsync<HousingListing>(
                    row => row.Id == HousingListingId.From(page), row => row.Hide("Reported.", null, now));
                break;
            case "marketplace":
                await ChangeAsync<MarketplaceListing>(
                    row => row.Id == MarketplaceListingId.From(page),
                    row => row.Hide("Reported.", null, now).IsSuccess.Should().BeTrue());
                break;
            case "provider":
                await ChangeAsync<Provider>(
                    row => row.Id == ProviderId.From(page),
                    row => row.Suspend(now, "Reported.").IsSuccess.Should().BeTrue());
                break;
            case "organization":
                await ChangeAsync<Organization>(
                    row => row.Id == OrganizationId.From(page), row => row.Hide("Reported.", null, now));
                break;
            case "job":
                await ChangeAsync<JobPosting>(
                    row => row.Id == JobPostingId.From(page),
                    row => row.Hide("Reported.", null, now).IsSuccess.Should().BeTrue());
                break;
            default:
                await DataAsync(await owner.Client.DeleteAsync(Pages[kind] + page));
                break;
        }
    }

    /// <summary>A notice comes back as a draft, and is checked and published again.</summary>
    protected async Task PutBackAsync(ListingPerson owner, string kind, Guid page)
    {
        var now = DateTimeOffset.UtcNow;

        switch (kind)
        {
            case "post":
                await ChangeAsync<CommunityPost>(
                    row => row.Id == CommunityPostId.From(page),
                    row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
                break;
            case "event":
                await ChangeAsync<CommunityEvent>(
                    row => row.Id == CommunityEventId.From(page), row => row.Clear(null, now));
                break;
            case "guide":
                await ChangeAsync<Guide>(
                    row => row.Id == GuideId.From(page), row => row.Unhide().IsSuccess.Should().BeTrue());
                break;
            case "housing":
                await ChangeAsync<HousingListing>(
                    row => row.Id == HousingListingId.From(page), row => row.Clear(null, now));
                break;
            case "marketplace":
                await ChangeAsync<MarketplaceListing>(
                    row => row.Id == MarketplaceListingId.From(page),
                    row => row.Unhide(null, now).IsSuccess.Should().BeTrue());
                break;
            case "provider":
                await ChangeAsync<Provider>(
                    row => row.Id == ProviderId.From(page), row => row.Reinstate(now).IsSuccess.Should().BeTrue());
                break;
            case "organization":
                await ChangeAsync<Organization>(
                    row => row.Id == OrganizationId.From(page), row => row.Clear(null, now));
                break;
            case "job":
                await ChangeAsync<JobPosting>(
                    row => row.Id == JobPostingId.From(page),
                    row => row.Unhide(null, now).IsSuccess.Should().BeTrue());
                break;
            default:
                await owner.SendAsync($"{Pages[kind]}{page}/restore", new { });
                await PublishNoticeAsync(owner, page);
                break;
        }
    }

    protected Task HideCommentAsync(Guid comment) => ChangeAsync<Comment>(
        row => row.Id == CommentId.From(comment), row => row.HidePendingReview().IsSuccess.Should().BeTrue());

    protected Task RestoreCommentAsync(Guid comment) => ChangeAsync<Comment>(
        row => row.Id == CommentId.From(comment), row => row.RestoreFromModeration().IsSuccess.Should().BeTrue());
}
