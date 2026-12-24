using Diaspora.IntegrationTests.Common;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// An employer's own list, page after page, on PostgreSQL (24 Dec 2026).
/// <para>
/// A draft has no day of publication. PostgreSQL puts such a row first and SQLite puts it last, and the next page has
/// to begin after it on both. What else the list holds is in <see cref="BackOnOfferTests"/>. Skipped unless
/// <see cref="PostgresTestDatabase"/> names a migrated, disposable database.
/// </para>
/// </summary>
[Collection(PostgresCollection.Name)]
public sealed class EmployerJobsPostgresTests : IdentityTestBase<PostgresWebApplicationFactory>
{
    private const string Jobs = "/api/v1/jobs";

    public EmployerJobsPostgresTests(PostgresWebApplicationFactory factory) : base(factory) { }

    [PostgresFact]
    public async Task On_postgres_an_employer_reads_on_past_a_draft()
    {
        var person = Factory.Person((await RegisterVerifiedMemberAsync()).Auth);
        var employerId = await EmployerAsync(person);

        var oldest = await JobAsync(person, employerId, isPublished: false);
        var published = await JobAsync(person, employerId, isPublished: true);
        var draft = await JobAsync(person, employerId, isPublished: false);
        var newest = await JobAsync(person, employerId, isPublished: true);

        (await PageAfterPageAsync(person, employerId)).Should().Equal(newest, draft, published, oldest);
    }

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
            title = $"Test {Guid.NewGuid():N}",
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

    /// <summary>One job on each page, so that every job is once the last one of a page.</summary>
    private static async Task<List<Guid>> PageAfterPageAsync(ListingPerson person, Guid employerId)
    {
        var found = new List<Guid>();
        string? cursor = null;

        do
        {
            var page = await DataAsync(await person.PostAsync(
                $"{Jobs}/search", new { employerId, openOnly = false, cursor, limit = 1 }));
            found.AddRange(page.GetProperty("items").EnumerateArray().Select(job => job.GetProperty("jobId").GetGuid()));
            cursor = page.TryGetProperty("nextCursor", out var next) ? next.GetString() : null;
        }
        while (cursor is not null && found.Count < 10);

        return found;
    }
}
