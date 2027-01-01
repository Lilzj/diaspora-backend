using System.Net.Http.Json;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// One of everything a member can publish and staff can take down, made over HTTP the way a member makes it
/// (23 Dec 2026).
/// <para>
/// Each is given some words that no other row has, in whatever an erasure promises to delete of it. For most that is
/// the whole thing. A business, an event and an organisation can outlive whoever ran them, and there it is how to reach
/// that person.
/// </para>
/// </summary>
public static class PublishedThingsTestDriver
{
    private const string Phone = "+447700900123";
    private const string Guides = "/api/v1/guides";
    private const string Jobs = "/api/v1/jobs";
    private const string Providers = "/api/v1/providers";
    private const string Events = "/api/v1/community-life/events";
    private const string Organisations = "/api/v1/community-life/organizations";

    /// <summary>Words that no other row has, so that a test can ask whether they are left anywhere.</summary>
    public static string UniqueWords() => $"kept{Guid.NewGuid():N}";

    public static Task<Guid> PublishPostAsync(this ListingPerson owner, string words) =>
        owner.MakeAsync(
            "/api/v1/community/posts",
            new { body = words, category = "Traffic", urgency = "Normal", publish = true },
            "postId");

    /// <summary>Under somebody else's post, which stays.</summary>
    public static async Task<Guid> PublishCommentAsync(this ListingPerson owner, ListingPerson other, string words)
    {
        var post = await other.PublishPostAsync("Is the market open on Friday?");

        return await owner.MakeAsync($"/api/v1/community/posts/{post}/comments", new { body = words }, "commentId");
    }

    public static async Task<Guid> PublishGuideAsync(this ListingPerson owner, string words)
    {
        var id = await owner.DraftGuideAsync(words);

        await owner.SendAsync($"{Guides}/{id}/publish", new { revisionNotes = "First edition." });

        return id;
    }

    /// <summary>One that is written, and only has to be published.</summary>
    public static async Task<Guid> DraftGuideAsync(this ListingPerson owner, string words)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var id = await owner.MakeAsync(
            Guides, new { title = words, categoryKey = "immigration", language = "en", countryCode = "NG" }, "guideId");
        var section = new
        {
            sectionId = Guid.NewGuid(),
            title = "What to do",
            order = 0,
            blocks = new[]
            {
                new { blockId = Guid.NewGuid(), kind = "Markdown", order = 0, content = $"{words}: take the form." }
            }
        };

        await ListingsTestDriver.DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Guides}/{id}",
            new { title = words, countryCode = "NG", sections = new[] { section } },
            ListingsTestDriver.JsonOptions));

        return id;
    }

    /// <summary>With a seller profile that says the same.</summary>
    public static async Task<Guid> PublishListingAsync(this ListingPerson owner, string words)
    {
        await owner.SellerAsync(words);

        return await owner.ItemAsync(words);
    }

    /// <summary>With a landlord profile that says the same.</summary>
    public static async Task<Guid> PublishHomeAsync(this ListingPerson owner, string words)
    {
        await owner.LandlordAsync(words);

        return await owner.HomeAsync(words);
    }

    /// <summary>With an employer that says the same.</summary>
    public static async Task<Guid> PublishJobAsync(this ListingPerson owner, string words)
    {
        var id = await owner.DraftJobAsync(words);
        await owner.SendAsync($"{Jobs}/{id}/publish", new { openImmediately = true });

        return id;
    }

    /// <summary>With an employer that says the same. Nobody else can see it yet.</summary>
    public static async Task<Guid> DraftJobAsync(this ListingPerson owner, string words)
    {
        var employer = await owner.MakeAsync(
            $"{Jobs}/employers",
            new
            {
                displayName = words,
                organizationType = "Company",
                countryCode = "GB",
                description = $"{words}, since 2019."
            },
            "employerId");

        return await owner.MakeAsync(
            $"{Jobs}/",
            new
            {
                employerId = employer,
                title = words,
                description = $"{words}: a role described at enough length to be valid.",
                categoryKey = "healthcare",
                jobType = "FullTime",
                experienceLevel = "Mid",
                countryCode = "GB",
                cityName = "London"
            },
            "jobId");
    }

    public static async Task<Guid> PublishBusinessAsync(this ListingPerson owner, string words)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var id = await owner.DraftBusinessAsync(words);
        await ListingsTestDriver.DataAsync(await owner.Client.PutAsJsonAsync(
            $"{Providers}/{id}/status", new { status = "Active" }, ListingsTestDriver.JsonOptions));

        return id;
    }

    /// <summary>One that is not open yet.</summary>
    public static Task<Guid> DraftBusinessAsync(this ListingPerson owner, string words) =>
        owner.MakeAsync(
            Providers,
            new
            {
                name = $"Kitchen {Guid.NewGuid():N}",
                providerType = "Business",
                category = "Restaurants",
                description = "Home cooking from Accra.",
                cityName = "London",
                countryCode = "GB",
                addressLine = words,
                phone = Phone
            },
            "providerId");

    public static async Task<Guid> PublishEventAsync(this ListingPerson owner, string words, Guid? organisation = null)
    {
        var id = await owner.DraftEventAsync(words, organisation);
        await owner.SendAsync($"{Events}/{id}/publish", new { });

        return id;
    }

    /// <summary>One that nobody else can see yet, their own or an organisation's.</summary>
    public static Task<Guid> DraftEventAsync(this ListingPerson owner, string words, Guid? organisation = null)
    {
        var starts = DateTimeOffset.UtcNow.AddDays(14);

        return owner.MakeAsync(
            Events,
            new
            {
                title = $"Supper {Guid.NewGuid():N}",
                summary = "An evening for everybody.",
                categoryKey = "community-meeting",
                startsAt = starts,
                endsAt = starts.AddHours(3),
                countryCode = "GB",
                cityName = "London",
                venue = new { name = "Community Hall", addressLine1 = "1 High Street" },
                requiresRsvp = true,
                contact = Contact(words),
                organizationId = organisation
            },
            "eventId");
    }

    public static async Task<Guid> PublishOrganisationAsync(this ListingPerson owner, string words)
    {
        var id = await owner.DraftOrganisationAsync(words);
        await owner.SendAsync($"{Organisations}/{id}/publish", new { });

        return id;
    }

    /// <summary>One whose page nobody else can see yet.</summary>
    public static Task<Guid> DraftOrganisationAsync(this ListingPerson owner, string words) =>
        owner.MakeAsync(
            Organisations,
            new
            {
                name = $"Association {Guid.NewGuid():N}",
                summary = "A body for everybody.",
                organizationTypeKey = "cultural-association",
                countryCode = "GB",
                cityName = "London",
                mission = "To look after each other.",
                contact = Contact(words)
            },
            "organizationId");

    /// <summary>Posts something that answers with what it made, and says which it was.</summary>
    public static async Task<Guid> MakeAsync(this ListingPerson person, string path, object body, string id) =>
        (await ListingsTestDriver.DataAsync(await person.PostAsync(path, body))).GetProperty(id).GetGuid();

    /// <summary>Posts something that has to succeed.</summary>
    public static async Task SendAsync(this ListingPerson person, string path, object body) =>
        await ListingsTestDriver.DataAsync(await person.PostAsync(path, body));

    private static object Contact(string words) =>
        new { phone = Phone, email = "amara@example.test", contactName = words };
}
