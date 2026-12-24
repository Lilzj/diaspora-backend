using System.Net.Http.Json;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Common;

/// <summary>Something a member put up, the address it opens at, and a picture that is on it.</summary>
internal sealed record PicturedPage(Guid Id, string Path, Guid Picture);

/// <summary>
/// One of every page that shows a picture, made over HTTP the way a member makes it (23 Dec 2026): for the suites that
/// ask who else sees the picture.
/// </summary>
internal static class PagePicturesTestDriver
{
    public const string Life = "/api/v1/community-life";
    public const string Guides = "/api/v1/guides";
    public const string Posts = "/api/v1/community/posts";
    public const string Jobs = "/api/v1/jobs";

    /// <summary>What anybody can open, with an account or without one.</summary>
    public static readonly string[] OpenToAnybody =
        ["event", "organization", "guide", "text of a guide", "employer", "shop", "landlord"];

    /// <summary>What a member has to be signed in to read.</summary>
    public static readonly string[] OpenToMembers = ["post", "poll", "comment"];

    /// <summary>One page of a kind, published, by the name it has in the two lists above.</summary>
    public static Task<PicturedPage> MakeAsync(this ListingPerson owner, string kind) => kind switch
    {
        "event" => owner.EventAsync(),
        "organization" => owner.OrganizationAsync(),
        "guide" => owner.GuideAsync(),
        "text of a guide" => owner.IllustratedGuideAsync(),
        "employer" => owner.EmployerPageAsync(),
        "shop" => owner.ShopAsync(),
        "landlord" => owner.LandlordPageAsync(),
        "post" => owner.PostWithPhotoAsync(),
        "poll" => owner.PollWithPictureAsync(),
        "comment" => owner.CommentWithPictureAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "No page of this kind is made here.")
    };

    // ── Community life ───────────────────────────────────────────────────────────────────────

    public static async Task<PicturedPage> EventAsync(
        this ListingPerson organizer, Guid? organizationId = null, bool publish = true)
    {
        var cover = await organizer.PictureAsync();
        var starts = DateTimeOffset.UtcNow.AddDays(14);

        var id = (await DataAsync(await organizer.PostAsync($"{Life}/events", new
        {
            title = $"Supper {Guid.NewGuid():N}",
            summary = "Everybody brings something to eat.",
            categoryKey = "community-meeting",
            organizationId,
            startsAt = starts,
            endsAt = starts.AddHours(3),
            countryCode = "GB",
            cityName = "London",
            venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
            media = new[] { new { mediaId = cover, role = "Cover" } }
        }))).GetProperty("eventId").GetGuid();

        var page = new PicturedPage(id, $"{Life}/events/{id}", cover);

        if (publish)
        {
            await organizer.DoAsync(page, "publish");
        }

        return page;
    }

    public static async Task<PicturedPage> OrganizationAsync(this ListingPerson owner, bool publish = true)
    {
        var logo = await owner.PictureAsync();

        var id = (await DataAsync(await owner.PostAsync($"{Life}/organizations", new
        {
            name = $"Test Association {Guid.NewGuid():N}",
            summary = "A body created by the integration suite.",
            organizationTypeKey = "cultural-association",
            countryCode = "GB",
            cityName = "London",
            mission = "To look after each other.",
            membershipPolicy = "Open",
            media = new[] { new { mediaId = logo, role = "Logo" } }
        }))).GetProperty("organizationId").GetGuid();

        var page = new PicturedPage(id, $"{Life}/organizations/{id}", logo);

        if (publish)
        {
            await owner.DoAsync(page, "publish");
        }

        return page;
    }

    /// <summary>Joins an open organization, which admits at once.</summary>
    public static async Task<Guid> JoinAsync(this ListingPerson person, PicturedPage organization) =>
        (await DataAsync(await person.PostAsync($"{organization.Path}/members", new { })))
        .GetProperty("membershipId").GetGuid();

    // ── Guides ───────────────────────────────────────────────────────────────────────────────

    public static async Task<PicturedPage> GuideAsync(this ListingPerson author, bool publish = true)
    {
        var hero = await author.PictureAsync();
        var page = await author.DraftGuideAsync(hero);

        await author.WriteGuideAsync(page.Id);
        await DataAsync(await author.PostAsync($"{page.Path}/media", new { mediaId = hero, role = "Hero" }));

        if (publish)
        {
            await author.DoAsync(page, "publish");
        }

        return page;
    }

    /// <summary>A guide with its picture between two paragraphs, where only the text names it.</summary>
    public static async Task<PicturedPage> IllustratedGuideAsync(this ListingPerson author)
    {
        var picture = await author.PictureAsync();
        var page = await author.DraftGuideAsync(picture);

        await author.WriteGuideAsync(page.Id, picture);
        await author.DoAsync(page, "publish");

        return page;
    }

    /// <summary>Saves the whole text of a guide: one paragraph, and a picture under it if there is one.</summary>
    public static async Task WriteGuideAsync(
        this ListingPerson author, Guid guide, Guid? picture = null, string visibility = "Public")
    {
        var blocks = new List<object>
        {
            new { blockId = Guid.NewGuid(), kind = "Markdown", order = 0, content = "Take the form, the fee and one hour of patience." }
        };

        if (picture is not null)
        {
            blocks.Add(new { blockId = Guid.NewGuid(), kind = "Image", order = 1, content = "The queue at nine.", mediaId = picture });
        }

        await DataAsync(await author.Client.PutAsJsonAsync($"{Guides}/{guide}", new
        {
            title = "Renewing a passport",
            countryCode = "NG",
            visibility,
            sections = new[] { new { sectionId = Guid.NewGuid(), title = "What to do", order = 0, blocks } }
        }, JsonOptions));
    }

    private static async Task<PicturedPage> DraftGuideAsync(this ListingPerson author, Guid picture)
    {
        // A title of its own: its web address is made from it, and only so many guides share one.
        var id = (await DataAsync(await author.PostAsync(Guides, new
        {
            title = $"Renewing a passport {Guid.NewGuid():N}",
            categoryKey = "immigration",
            language = "en",
            countryCode = "NG"
        }))).GetProperty("guideId").GetGuid();

        return new PicturedPage(id, $"{Guides}/{id}", picture);
    }

    // ── Posts and comments ───────────────────────────────────────────────────────────────────

    public static async Task<PicturedPage> PostWithPhotoAsync(
        this ListingPerson author, string visibility = "Public", bool publish = true)
    {
        var photo = await author.PictureAsync();

        var id = (await DataAsync(await author.PostAsync(Posts, new
        {
            body = "The market is open until six.",
            category = "Traffic",
            urgency = "Normal",
            visibility,
            publish,
            attachments = new[] { new { kind = "image", mediaId = photo } }
        }))).GetProperty("postId").GetGuid();

        return new PicturedPage(id, $"{Posts}/{id}", photo);
    }

    /// <summary>A question whose first answer has a picture. The page is the post it was asked in.</summary>
    private static async Task<PicturedPage> PollWithPictureAsync(this ListingPerson author)
    {
        var picture = await author.PictureAsync();

        var id = (await DataAsync(await author.PostAsync(Posts, new
        {
            body = "Where shall we meet on Saturday?",
            category = "Community",
            urgency = "Normal",
            visibility = "Public",
            publish = true,
            poll = new
            {
                question = "Where shall we meet on Saturday?",
                options = new[]
                {
                    new { label = "At the market", imageMediaId = (Guid?)picture },
                    new { label = "Somewhere else", imageMediaId = (Guid?)null }
                }
            }
        }))).GetProperty("postId").GetGuid();

        return new PicturedPage(id, $"{Posts}/{id}", picture);
    }

    private static async Task<PicturedPage> CommentWithPictureAsync(this ListingPerson author) =>
        await author.CommentAsync(await author.PostWithPhotoAsync());

    /// <summary>A comment with a picture. The page is the post it is under.</summary>
    public static async Task<PicturedPage> CommentAsync(this ListingPerson author, PicturedPage post)
    {
        var picture = await author.PictureAsync();

        var id = (await DataAsync(await author.PostAsync(
                $"{post.Path}/comments", new { body = "This is what it looks like now.", attachmentMediaId = picture })))
            .GetProperty("commentId").GetGuid();

        return new PicturedPage(id, post.Path, picture);
    }

    // ── Work, shops and landlords ────────────────────────────────────────────────────────────

    public static async Task<PicturedPage> EmployerPageAsync(this ListingPerson owner)
    {
        var id = (await DataAsync(await owner.PostAsync(
                $"{Jobs}/employers",
                new { displayName = "Harbour Clinic", organizationType = "Healthcare", countryCode = "GB" })))
            .GetProperty("employerId").GetGuid();
        var page = new PicturedPage(id, $"{Jobs}/employers/{id}", await owner.PictureAsync());

        await owner.BrandAsync(page, page.Picture);

        return page;
    }

    /// <summary>Saves an employer's page with this logo.</summary>
    public static async Task BrandAsync(this ListingPerson owner, PicturedPage employer, Guid? logo) =>
        await DataAsync(await owner.Client.PutAsJsonAsync(employer.Path, new
        {
            displayName = "Harbour Clinic",
            organizationType = "Healthcare",
            countryCode = "GB",
            logoMediaId = logo
        }, JsonOptions));

    public static async Task<PicturedPage> ShopAsync(this ListingPerson owner)
    {
        var id = await owner.SellerAsync("Ama's Attic");
        var banner = await owner.PictureAsync();

        await DataAsync(await owner.EditSellerAsync("Ama's Attic", logo: null, banner));

        return new PicturedPage(id, $"{Marketplace}/sellers/{id}", banner);
    }

    private static async Task<PicturedPage> LandlordPageAsync(this ListingPerson owner)
    {
        var logo = await owner.PictureAsync();
        var id = await owner.LandlordAsync("Ama Lets", logo: logo);

        return new PicturedPage(id, $"{Housing}/landlords/{id}", logo);
    }

    // ── What is done to a page ───────────────────────────────────────────────────────────────

    /// <summary>"publish", "archive" or "restore".</summary>
    public static async Task DoAsync(this ListingPerson owner, PicturedPage page, string action) =>
        await DataAsync(await owner.PostAsync($"{page.Path}/{action}", new { }));

    /// <summary>Takes the picture off its page, the way its owner does.</summary>
    public static async Task TakeOffAsync(this ListingPerson owner, string kind, PicturedPage page)
    {
        switch (kind)
        {
            case "event" or "organization":
                await DataAsync(await owner.Client.DeleteAsync($"{page.Path}/media/{page.Picture}"));
                break;
            case "guide":
                await DataAsync(await owner.Client.DeleteAsync($"{page.Path}/media/{page.Picture}/hero"));
                break;
            case "text of a guide":
                await owner.WriteGuideAsync(page.Id);
                break;
            case "employer":
                await owner.BrandAsync(page, logo: null);
                break;
            case "shop":
                await DataAsync(await owner.EditSellerAsync("Ama's Attic", logo: null, banner: Guid.Empty));
                break;
            case "landlord":
                await DataAsync(await owner.Client.PatchAsJsonAsync(
                    $"{Housing}/landlords/me", new { logoMediaId = Guid.Empty }, JsonOptions));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Nothing is taken off a page of this kind here.");
        }
    }

    /// <summary>Changes who an event or an organization is for.</summary>
    public static async Task ShowToAsync(this ListingPerson owner, PicturedPage page, string visibility) =>
        await DataAsync(await owner.Client.PatchAsJsonAsync(page.Path, new { visibility }, JsonOptions));
}
