using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An owner's own homes, items and jobs, page after page, on PostgreSQL (24 Dec 2026).
/// <para>
/// A draft has no day of publication. PostgreSQL puts such a row first and SQLite puts it last, and the next page has
/// to begin after it on both. What else the lists hold is in <see cref="BackOnOfferTests"/>. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class OwnListsPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Jobs = "/api/v1/jobs";

    public OwnListsPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_a_landlord_reads_on_past_a_draft()
    {
        var person = await PersonAsync();
        await person.LandlordAsync("The Integration Suite");

        await ReadsOnPastADraftAsync(
            isPublished => person.HomeAsync(Title(), isPublished),
            cursor => person.GetAsync(Mine($"{ListingsTestDriver.Housing}/listings", cursor)),
            "id");
    }

    [PostgresFact]
    public async Task On_postgres_a_seller_reads_on_past_a_draft()
    {
        var person = await PersonAsync();
        await person.SellerAsync("The Integration Suite");

        await ReadsOnPastADraftAsync(
            isPublished => person.ItemAsync(Title(), isPublished),
            cursor => person.GetAsync(Mine($"{ListingsTestDriver.Marketplace}/listings", cursor)),
            "listingId");
    }

    [PostgresFact]
    public async Task On_postgres_an_employer_reads_on_past_a_draft()
    {
        var person = await PersonAsync();
        var employerId = await EmployerAsync(person);

        await ReadsOnPastADraftAsync(
            isPublished => JobAsync(person, employerId, isPublished),
            async cursor => await DataAsync(await person.PostAsync(
                $"{Jobs}/search", new { employerId, openOnly = false, cursor, limit = 1 })),
            "jobId");
    }

    /// <summary>One on each page, so that each is once the last one of a page.</summary>
    private static async Task ReadsOnPastADraftAsync(
        Func<bool, Task<Guid>> add, Func<string?, Task<JsonElement>> read, string id)
    {
        var oldest = await add(false);
        var published = await add(true);
        var draft = await add(false);
        var newest = await add(true);

        var found = new List<Guid>();
        string? cursor = null;

        do
        {
            var page = await read(cursor);
            found.AddRange(page.GetProperty("items").EnumerateArray().Select(row => row.GetProperty(id).GetGuid()));
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null && found.Count < 10);

        found.Should().Equal(newest, draft, published, oldest);
    }

    private static string Mine(string route, string? cursor) =>
        $"{route}/mine?limit=1" + (cursor is null ? "" : $"&cursor={Uri.EscapeDataString(cursor)}");

    private static string Title() => $"Test {Guid.NewGuid():N}";

    private async Task<ListingPerson> PersonAsync() => Factory.Person((await RegisterVerifiedMemberAsync()).Auth);

    private static async Task<Guid> EmployerAsync(ListingPerson person)
    {
        var employer = await DataAsync(await person.PostAsync($"{Jobs}/employers", new
        {
            displayName = $"The Integration Suite {Guid.NewGuid():N}",
            organizationType = "Company",
            countryCode = "SM"
        }));

        return employer.GetProperty("employerId").GetGuid();
    }

    private static async Task<Guid> JobAsync(ListingPerson person, Guid employerId, bool isPublished)
    {
        var job = await DataAsync(await person.PostAsync(Jobs, new
        {
            employerId,
            title = Title(),
            summary = "Created by the integration suite.",
            description = "Full training is given, and the hours are regular.",
            categoryKey = "hospitality",
            jobType = "FullTime",
            experienceLevel = "Entry",
            countryCode = "SM",
            cityName = "Serravalle"
        }));
        var id = job.GetProperty("jobId").GetGuid();

        if (isPublished)
        {
            await DataAsync(await person.PostAsync($"{Jobs}/{id}/publish", new { }));
        }

        return id;
    }
}
