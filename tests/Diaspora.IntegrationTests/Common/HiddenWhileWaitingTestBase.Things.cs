using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Diaspora.Domain.Abstractions;
using Diaspora.Modules.Financial.Application.Services;
using Diaspora.Modules.Financial.Domain.Accounts;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.SharedKernel.Identity;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using CommunityAggregate = Diaspora.Modules.CommunityProgramme.Domain.Communities.Community;

namespace Diaspora.IntegrationTests.Common;

/// <summary>
/// A place in the Seychelles, where no other test puts anything: what is counted around it is a test's own.
/// </summary>
public sealed record TestStreet(double Latitude, double Longitude)
{
    /// <summary>The two kilometres around it, as a query string.</summary>
    public string Near => string.Create(
        CultureInfo.InvariantCulture, $"latitude={Latitude}&longitude={Longitude}&radiusKm=2");
}

/// <summary>One of everything a member can put up, each published the way the app does it.</summary>
public abstract partial class HiddenWhileWaitingTestBase
{
    protected const string Country = "SC";

    private const string City = "Victoria";

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    /// <summary>A word nobody else uses, to search for.</summary>
    protected static string Words(string start) => $"{start}{Guid.NewGuid():N}"[..18];

    /// <summary>A picture of the member's own, for what may not be published without one.</summary>
    protected static async Task<Guid> PictureAsync(WaitingTestMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(OnePixelPng);

        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "front.png");
        form.Add(new StringContent("image"), "kind");

        return (await DataAsync(await member.Client.PostAsync("/api/v1/media/uploads/direct", form)))
            .GetProperty("mediaId").GetGuid();
    }

    /// <summary>One thing for sale, and the shop it is in, which is made with the first.</summary>
    protected static async Task<(Guid Shop, Guid Item)> ItemAsync(
        WaitingTestMember seller, string title, TestStreet street, int quantity = 1, string category = "bicycles")
    {
        ArgumentNullException.ThrowIfNull(seller);
        ArgumentNullException.ThrowIfNull(street);

        const string root = "/api/v1/marketplace";

        var dashboard = await seller.Client.GetAsync($"{root}/sellers/me/dashboard");
        var shop = dashboard.StatusCode == HttpStatusCode.OK
            ? (await DataAsync(dashboard)).GetProperty("seller").GetProperty("sellerId").GetGuid()
            : (await PostAsync(seller, $"{root}/sellers", new
            {
                displayName = $"{title} and more",
                kind = "Individual",
                countryCode = Country
            })).GetProperty("sellerId").GetGuid();

        var item = (await PostAsync(seller, $"{root}/listings", new
        {
            title,
            description = $"{title}, used on Sundays only.",
            categoryKey = category,
            countryCode = Country,
            cityName = City,
            listingType = "Negotiable",
            condition = "Good",
            price = 75m,
            currency = "USD",
            isNegotiable = true,
            quantity,
            latitude = street.Latitude,
            longitude = street.Longitude,
            offersPickup = true,
            mediaIds = new[] { await PictureAsync(seller) }
        })).GetProperty("listingId").GetGuid();

        await PostAsync(seller, $"{root}/listings/{item}/publish", new { activateImmediately = true });

        return (shop, item);
    }

    protected static async Task<Guid> LandlordAsync(WaitingTestMember member, string name) =>
        (await PostAsync(member, "/api/v1/housing/landlords", new
        {
            displayName = name,
            kind = "Individual",
            countryCode = Country
        })).GetProperty("id").GetGuid();

    /// <summary>A home to let, not published yet.</summary>
    protected static async Task<Guid> HomeAsync(
        WaitingTestMember landlord, string title, TestStreet street, int units = 1)
    {
        ArgumentNullException.ThrowIfNull(street);

        return (await PostAsync(landlord, "/api/v1/housing/listings", new
        {
            title,
            summary = $"{title}: two rooms and a small garden.",
            accommodationTypeKey = "apartment",
            rentAmount = 400m,
            currencyCode = "USD",
            rentPeriod = "PerMonth",
            bedrooms = 2,
            bathrooms = 1m,
            totalUnits = units,
            countryCode = Country,
            cityName = City,
            latitude = street.Latitude,
            longitude = street.Longitude,
            media = new[] { new { mediaId = await PictureAsync(landlord), role = "Cover" } }
        })).GetProperty("id").GetGuid();
    }

    /// <summary>A job, and the employer it is with.</summary>
    protected static async Task<(Guid Employer, Guid Job)> JobAsync(
        WaitingTestMember member, string title, TestStreet street, Guid? employer = null)
    {
        ArgumentNullException.ThrowIfNull(street);

        const string root = "/api/v1/jobs";

        var with = employer ?? (await PostAsync(member, $"{root}/employers", new
        {
            displayName = $"{title} and Partners",
            organizationType = "Company",
            countryCode = Country
        })).GetProperty("employerId").GetGuid();

        var job = (await PostAsync(member, $"{root}/", new
        {
            employerId = with,
            title,
            description = $"{title}: three days a week, and somebody shows you how it is done.",
            categoryKey = "healthcare",
            jobType = "FullTime",
            experienceLevel = "Mid",
            countryCode = Country,
            cityName = City,
            latitude = street.Latitude,
            longitude = street.Longitude
        })).GetProperty("jobId").GetGuid();

        await PostAsync(member, $"{root}/{job}/publish", new
        {
            openImmediately = true,
            closingAt = DateTimeOffset.UtcNow.AddDays(5)
        });

        return (with, job);
    }

    protected static async Task<Guid> BusinessAsync(WaitingTestMember owner, string name, TestStreet street)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(street);

        const string root = "/api/v1/providers";

        var business = (await PostAsync(owner, root, new
        {
            name,
            providerType = "Business",
            category = "Restaurants",
            cityName = City,
            countryCode = Country,
            latitude = street.Latitude,
            longitude = street.Longitude,
            phone = "+2484000123"
        })).GetProperty("providerId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync(
            $"{root}/{business}/status", new { status = "Active" }, JsonOptions));

        return business;
    }

    /// <summary>A creator's page, made by opening it, that says something about them.</summary>
    protected static async Task<Guid> CreatorAsync(WaitingTestMember member, string bio)
    {
        ArgumentNullException.ThrowIfNull(member);

        const string root = "/api/v1/creators/me";

        var creator = (await GetAsync(member.Client, root)).GetProperty("creatorId").GetGuid();

        await DataAsync(await member.Client.PutAsJsonAsync(
            root, new { bio, isDiscoverable = true }, JsonOptions));

        return creator;
    }

    protected static async Task<Guid> UpdateAsync(
        WaitingTestMember author,
        string body,
        TestStreet street,
        string category = "Traffic",
        Guid? publishAsOrganizationId = null)
    {
        ArgumentNullException.ThrowIfNull(street);

        return (await PostAsync(author, "/api/v1/community/posts", new
        {
            body,
            category,
            publishAsOrganizationId,
            urgency = "Normal",
            countryCode = Country,
            cityName = City,
            latitude = street.Latitude,
            longitude = street.Longitude,
            publish = true
        })).GetProperty("postId").GetGuid();
    }

    protected static async Task<Guid> EventAsync(
        WaitingTestMember organizer, string title, TestStreet street, Guid? organizationId = null)
    {
        ArgumentNullException.ThrowIfNull(street);

        const string root = "/api/v1/community-life/events";

        var starts = DateTimeOffset.UtcNow.AddDays(2);
        var id = (await PostAsync(organizer, root, new
        {
            title,
            summary = "Everybody brings something to eat.",
            categoryKey = "community-meeting",
            organizationId,
            startsAt = starts,
            endsAt = starts.AddHours(3),
            timeZoneId = "UTC",
            countryCode = Country,
            cityName = City,
            venue = new { name = "The clock tower", latitude = street.Latitude, longitude = street.Longitude },
            requiresRsvp = true
        })).GetProperty("eventId").GetGuid();

        await PostAsync(organizer, $"{root}/{id}/publish");

        return id;
    }

    /// <summary>The same thing every week, published with its dates.</summary>
    protected static async Task<Guid> SeriesAsync(WaitingTestMember organizer, string title) =>
        (await PostAsync(organizer, "/api/v1/community-life/events/series", new
        {
            title,
            summary = "Every week at the same time.",
            categoryKey = "community-meeting",
            startDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
            startTime = "18:00:00",
            durationMinutes = 90,
            timeZoneId = "UTC",
            recurrence = new { frequency = "Weekly", interval = 1 },
            countryCode = Country,
            cityName = City,
            venue = new { name = "The library" },
            publish = true
        })).GetProperty("seriesId").GetGuid();

    protected static async Task<Guid> OrganizationAsync(WaitingTestMember owner, string name, TestStreet street)
    {
        ArgumentNullException.ThrowIfNull(street);

        const string root = "/api/v1/community-life/organizations";

        var id = (await PostAsync(owner, root, new
        {
            name,
            summary = "People who look after each other.",
            organizationTypeKey = "cultural-association",
            countryCode = Country,
            cityName = City,
            latitude = street.Latitude,
            longitude = street.Longitude,
            mission = "To look after each other.",
            membershipPolicy = "Open"
        })).GetProperty("organizationId").GetGuid();

        await PostAsync(owner, $"{root}/{id}/publish");

        return id;
    }

    protected static async Task JoinOrganizationAsync(
        WaitingTestMember person, Guid organization, WaitingTestMember owner, string role)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var members = $"/api/v1/community-life/organizations/{organization}/members";
        var membership = (await PostAsync(person, members)).GetProperty("membershipId").GetGuid();

        await DataAsync(await owner.Client.PutAsJsonAsync($"{members}/{membership}/role", new { role }, JsonOptions));
    }

    protected static async Task<Guid> GuideAsync(WaitingTestMember author, string title)
    {
        ArgumentNullException.ThrowIfNull(author);

        const string root = "/api/v1/guides";

        var guide = (await PostAsync(author, root, new
        {
            title,
            categoryKey = "getting-started",
            language = "en",
            countryCode = Country
        })).GetProperty("guideId").GetGuid();

        await DataAsync(await author.Client.PutAsJsonAsync(
            $"{root}/{guide}",
            new
            {
                title,
                countryCode = Country,
                sections = new[]
                {
                    new
                    {
                        sectionId = Guid.NewGuid(),
                        title = "What to do",
                        order = 0,
                        blocks = new[]
                        {
                            new
                            {
                                blockId = Guid.NewGuid(),
                                kind = "Markdown",
                                order = 0,
                                content = "Take the form, the fee and one hour of patience."
                            }
                        }
                    }
                }
            },
            JsonOptions));

        await PostAsync(author, $"{root}/{guide}/publish", new { revisionNotes = "First edition." });

        return guide;
    }

    /// <summary>A community anybody can find, and its address.</summary>
    protected async Task<string> CommunityAsync(WaitingTestMember owner, string name)
    {
        var id = (await PostAsync(owner, "/api/v1/communities", new
        {
            name,
            type = "NationalDiaspora",
            visibility = "Public",
            originCountryCode = Country
        })).GetProperty("communityId").GetGuid();

        // Opening one is a platform administrator's decision.
        return await Factory.ReadAsync(async db =>
        {
            var community = await db.Set<CommunityAggregate>().SingleAsync(row => row.Id == CommunityId.From(id));
            community.Open().IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();

            return community.Slug.Value;
        });
    }

    /// <summary>A guide at the top of a country's page of knowledge, which staff open when there is none yet.</summary>
    protected async Task OpenThePageOfTheCountryAsync(Guid guide)
    {
        const string page = $"/api/v1/knowledge/admin/countries/{Country}";

        var staff = await StaffAsync();
        var isNew = (await staff.Client.GetAsync(page)).StatusCode == HttpStatusCode.NotFound;

        if (isNew)
        {
            await PostAsync(staff, page, new { displayName = "Seychelles" });
        }

        await PostAsync(staff, $"{page}/featured", new { guideId = guide });

        if (isNew)
        {
            await PostAsync(staff, $"{page}/publish");
        }
    }

    /// <summary>Confirms who a member is to the money side, without which nobody raises or gives any.</summary>
    protected async Task MayRaiseAndGiveAsync(WaitingTestMember member)
    {
        ArgumentNullException.ThrowIfNull(member);

        await Factory.DrainOutboxAsync();

        using var scope = Factory.Services.CreateScope();

        var accounts = scope.ServiceProvider.GetRequiredService<IFinancialAccountRepository>();
        var identities = scope.ServiceProvider.GetRequiredService<FinancialIdentityService>();

        var account = await accounts.FindByOwnerAsync(member.Id, FinancialAccountType.Personal)
            ?? await identities.GetOrCreateAsync(member.Id, FinancialAccountType.Personal, "GBP");

        await identities.ActivateAsync(account);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync();
    }

    /// <summary>A published fundraiser, which stays in public when the account of whoever runs it goes.</summary>
    protected static async Task<Guid> FundraiserAsync(
        WaitingTestMember organizer, string picture, Guid? organizationId = null)
    {
        const string root = "/api/v1/communities/campaigns";

        var fundraiser = (await PostAsync(organizer, root, new
        {
            title = "A new roof",
            organizationId,
            summary = "Ours blew away.",
            story = "The whole story, at length.",
            category = "Repatriation",
            targetAmount = 100m,
            currency = "GBP",
            coverImage = picture,
            deadline = DateTimeOffset.UtcNow.AddDays(7),
            beneficiaryType = "Member",
            beneficiaryName = "Whoever runs it",
            countryCode = Country,
            acceptedTerms = true
        })).GetProperty("campaignId").GetGuid();

        await PostAsync(organizer, $"{root}/{fundraiser}/submit");
        await PostAsync(organizer, $"{root}/{fundraiser}/publish");

        return fundraiser;
    }
}
