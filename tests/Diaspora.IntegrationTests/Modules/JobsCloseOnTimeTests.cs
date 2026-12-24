using System.Net.Http.Json;
using System.Text.Json;
using Diaspora.IntegrationTests.Common;
using Diaspora.Modules.Financial.Domain.Enums;
using Diaspora.Modules.Jobs.Domain.Enums;
using FluentAssertions;
using Xunit;
using static Diaspora.IntegrationTests.Common.JobClosingTestDriver;
using static Diaspora.IntegrationTests.Common.ListingsTestDriver;

namespace Diaspora.IntegrationTests.Modules;

/// <summary>
/// A job closes when its closing date passes.
/// <para>
/// It used to stay in search until its employer closed it, and people who applied were refused. Closing is not the
/// end of hiring: interviews and offers mostly come after the closing date.
/// </para>
/// </summary>
[Collection(WorkCollection.Name)]
public sealed class JobsCloseOnTimeTests : PooledIdentityTestBase
{
    // Around where the driver's jobs are: north, south, east, west.
    private const string Viewport = "-4.60,-4.64,55.47,55.43";

    public JobsCloseOnTimeTests(CustomWebApplicationFactory factory) : base(factory) { }

    [Fact]
    public async Task A_job_whose_closing_date_passes_is_no_longer_found_suggested_or_counted()
    {
        var seeker = await PersonAsync();
        var others = await CountsAsync(seeker);

        var employer = await EmployerAsync();
        var ended = await employer.JobAsync();
        var open = await employer.JobAsync();

        (await FoundAsync(seeker)).Should().Contain([ended, open]);
        (await SuggestedAsync(seeker)).Should().Contain([ended, open]);
        (await CountsAsync(seeker)).Should().Equal(others.Select(count => count + 2));

        await Factory.LetTheDatePassAsync(ended);

        (await FoundAsync(seeker)).Should().Contain(open).And.NotContain(ended);
        (await SuggestedAsync(seeker)).Should().Contain(open).And.NotContain(ended);
        (await CountsAsync(seeker)).Should().Equal(others.Select(count => count + 1));
    }

    [Fact]
    public async Task Its_employer_still_sees_a_closed_job_and_who_applied_and_can_answer_them()
    {
        var employer = await EmployerAsync();
        var applicant = await PersonAsync();
        var job = await employer.JobAsync();
        var application = await ApplyAsync(applicant, job);

        await Factory.LetTheDatePassAsync(job);

        (await StatusAsync(employer, job)).Should().Be("Expired");

        var dashboard = await employer.Owner.GetAsync($"{JobsRoot}/employers/dashboard?employerId={employer.Id}");
        dashboard.GetProperty("openCount").GetInt32().Should().Be(0);
        dashboard.GetProperty("closedCount").GetInt32().Should().Be(1);
        Ids(dashboard.GetProperty("recentJobs"), "jobId").Should().Equal(job);

        (await ApplicationsAsync(employer.Owner, employer.Id)).Should().Equal((application, "Submitted"));

        await DecideAsync(employer, application, "UnderReview");

        (await ApplicationsAsync(applicant)).Should().Equal((application, "UnderReview"));
    }

    [Theory]
    [InlineData("somebody who applied accepts an offer")]
    [InlineData("its last place is counted off")]
    [InlineData("its employer says so")]
    public async Task A_closed_job_is_filled_when(string what)
    {
        var employer = await EmployerAsync();
        var applicant = await PersonAsync();
        var job = await employer.JobAsync();
        var application = await ApplyAsync(applicant, job);

        await Factory.LetTheDatePassAsync(job);
        (await StatusAsync(employer, job)).Should().Be("Expired");

        await (what switch
        {
            "somebody who applied accepts an offer" => HireAsync(employer, applicant, application),
            "its last place is counted off" => employer.Owner.SendToJobsAsync($"{JobsRoot}/{job}/places/fill", new { }),
            "its employer says so" => employer.Owner.SendToJobsAsync($"{JobsRoot}/{job}/close", new { outcome = "filled" }),
            _ => throw new ArgumentOutOfRangeException(nameof(what), what, "Not a way of filling a job.")
        });

        (await StatusAsync(employer, job)).Should().Be("Filled");
    }

    /// <summary>
    /// The first pass after a deploy closes jobs that ended long ago. The one message is about money: a promotion
    /// that somebody pays for ends with the job.
    /// </summary>
    [Fact]
    public async Task Only_somebody_who_pays_to_promote_it_hears_that_a_job_from_weeks_ago_has_closed()
    {
        var paying = await EmployerAsync();
        var other = await EmployerAsync();
        var applicant = await PersonAsync();
        var saver = await SaverAsync();
        var promoted = await paying.JobAsync();
        var plain = await other.JobAsync();

        foreach (var job in new[] { promoted, plain })
        {
            await ApplyAsync(applicant, job);
            await SaveAsync(saver, job);
        }

        var promotion = await Factory.BoostAsync(MonetizationSubjectType.Job, promoted, paying.Owner.Id);
        await Factory.DrainOutboxAsync();

        ListingPerson[] everybody = [paying.Owner, other.Owner, applicant, saver];
        var before = await TitlesAsync(everybody);

        await Factory.LetTheDatePassAsync(promoted, plain);
        await Factory.DrainOutboxAsync();

        (await Factory.PlacementStatusAsync(promotion)).Should().Be(PlacementStatus.Cancelled);

        var after = await TitlesAsync(everybody);
        after.Select((titles, person) => titles.Skip(before[person].Count)).Should().BeEquivalentTo(
            new string[][] { ["Your Boost has finished"], [], [], [] },
            options => options.WithStrictOrdering());
    }

    [Fact]
    public async Task Only_a_published_job_whose_date_has_passed_is_closed_and_only_once()
    {
        var employer = await EmployerAsync();
        var ended = await employer.JobAsync();
        var later = await employer.JobAsync();
        var withoutADate = await employer.JobAsync(closes: false);
        var draft = await employer.JobAsync(publish: false);

        await Factory.LetTheDatePassAsync(ended, draft);

        var first = await Factory.StoredJobsAsync(ended, later, withoutADate, draft);
        first.Select(job => job.Status).Should().Equal(
            JobStatus.Expired, JobStatus.Open, JobStatus.Open, JobStatus.Draft);

        (await Factory.CloseDueJobsAsync()).Should().Be(0);

        (await Factory.StoredJobsAsync(ended, later, withoutADate, draft)).Should().Equal(first);
    }

    [Fact]
    public async Task A_saved_job_that_has_closed_is_not_said_to_be_closing_soon()
    {
        var employer = await EmployerAsync();
        var saver = await SaverAsync();
        var ended = await employer.JobAsync();
        var open = await employer.JobAsync();

        await SaveAsync(saver, ended);
        await SaveAsync(saver, open);
        (await ClosingSoonAsync(saver)).Should().BeEquivalentTo([ended, open]);

        await Factory.LetTheDatePassAsync(ended);

        (await ClosingSoonAsync(saver)).Should().Equal(open);
    }

    // ── What people do ──────────────────────────────────────────────────────────────────────

    private async Task<ListingPerson> PersonAsync()
    {
        var (_, auth) = await RegisterVerifiedMemberAsync();

        return Factory.Person(auth);
    }

    private async Task<JobEmployer> EmployerAsync() => await (await PersonAsync()).HiringEmployerAsync();

    /// <summary>Somebody who can save jobs, which takes a candidate profile.</summary>
    private async Task<ListingPerson> SaverAsync()
    {
        var person = await PersonAsync();
        await person.SendToJobsAsync($"{JobsRoot}/candidate/profile", new { countryCode = JobCountry });

        return person;
    }

    private static async Task<Guid> ApplyAsync(ListingPerson applicant, Guid job) =>
        (await applicant.SendToJobsAsync($"{JobsRoot}/{job}/apply", new { })).GetProperty("applicationId").GetGuid();

    private static async Task SaveAsync(ListingPerson person, Guid job) =>
        await DataAsync(await person.Client.PutAsJsonAsync(
            $"{JobsRoot}/{job}/save", new { remindBeforeClosing = true }, JsonOptions));

    private static Task<JsonElement> DecideAsync(JobEmployer employer, Guid application, string status) =>
        employer.Owner.SendToJobsAsync($"{JobsRoot}/applications/{application}/decide", new { status });

    private static async Task<JsonElement> HireAsync(JobEmployer employer, ListingPerson applicant, Guid application)
    {
        await DecideAsync(employer, application, "Shortlisted");

        var offer = await employer.Owner.SendToJobsAsync($"{JobsRoot}/applications/{application}/offers", new
        {
            salaryAmount = 90_000,
            currencyCode = "SCR",
            salaryPeriod = "Yearly",
            expiresAt = DateTimeOffset.UtcNow.AddDays(10),
            extendImmediately = true
        });

        return await applicant.SendToJobsAsync(
            $"{JobsRoot}/offers/{offer.GetProperty("offerId").GetGuid()}/respond", new { accept = true });
    }

    // ── What people see ─────────────────────────────────────────────────────────────────────

    private static async Task<List<Guid>> FoundAsync(ListingPerson person) =>
        Ids((await person.GetAsync($"{JobsRoot}?country={JobCountry}&limit=50")).GetProperty("items"), "jobId");

    private async Task<List<Guid>> SuggestedAsync(ListingPerson person)
    {
        await Factory.DrainOutboxAsync();

        return Ids(
            (await person.GetAsync($"/api/v1/recommendations/jobs?country={JobCountry}&limit=100&refresh=true"))
                .GetProperty("items"),
            "targetId");
    }

    /// <summary>How many jobs are around the place, on the map there, and in the country.</summary>
    private static async Task<int[]> CountsAsync(ListingPerson person)
    {
        var area = await person.GetAsync(
            $"/api/v1/geo/area?latitude={JobLatitude}&longitude={JobLongitude}&countryCode={JobCountry}&name=Victoria");
        var map = await person.GetAsync($"/api/v1/location/map/clusters?bounds={Viewport}&resourceTypes=jobs");
        var country = await person.GetAsync($"/api/v1/location/countries/{JobCountry}?includeCounts=true");

        return
        [
            area.GetProperty("resourceCounts").GetProperty("jobs").GetInt32(),
            map.GetProperty("clusters").EnumerateArray()
                .Sum(cell => cell.GetProperty("counts").GetProperty("jobs").GetInt32()),
            country.GetProperty("counts").GetProperty("jobs").GetInt32()
        ];
    }

    private static async Task<string?> StatusAsync(JobEmployer employer, Guid job) =>
        (await employer.Owner.GetAsync($"{JobsRoot}/{job}")).GetProperty("status").GetString();

    /// <summary>Those an employer received, or those a person sent.</summary>
    private static async Task<List<(Guid, string?)>> ApplicationsAsync(ListingPerson person, Guid? employer = null)
    {
        var path = employer is null ? $"{JobsRoot}/applications/" : $"{JobsRoot}/applications/?employerId={employer}";

        return
        [
            .. (await person.GetAsync(path)).GetProperty("items").EnumerateArray()
                .Select(row => (row.GetProperty("applicationId").GetGuid(), row.GetProperty("status").GetString()))
        ];
    }

    private static async Task<List<Guid>> ClosingSoonAsync(ListingPerson person) =>
        Ids((await person.GetAsync($"{JobsRoot}/candidate/dashboard")).GetProperty("savedClosingSoon"), "jobId");

    private async Task<List<List<string>>> TitlesAsync(IEnumerable<ListingPerson> people)
    {
        var titles = new List<List<string>>();

        foreach (var person in people)
        {
            titles.Add([.. (await Factory.NoticesAsync(person.Id)).Select(notice => notice.Title)]);
        }

        return titles;
    }

    private static List<Guid> Ids(JsonElement items, string name) =>
        [.. items.EnumerateArray().Select(item => item.GetProperty(name).GetGuid())];
}
